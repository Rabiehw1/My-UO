#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers.Trainer;
using ClassicUO.Network.PacketHandlers.Helpers;

namespace ClassicUO.Game.Managers;

internal sealed class RepairBagRun(World world)
{
    internal enum Method { Blacksmithing, Tailoring, Carpentry, MendingOil }
    private enum Step { Idle, Next, InBackpack, GearTarget, MaterialTarget, Result, ReturnGear, Returned }
    private const int StepTimeoutMs = 15000;
    private const int PropertyRefreshMs = 500;
    private const ushort MendingOilGraphic = 0x3408;

    internal readonly record struct Order(uint Serial, uint Container, int X, int Y, Method Method);

    private static readonly Regex RequiresMendingOil = new(
        @"\b(?:paladin\s+sword|bane\s+of\s+the\s+undead|pitch\s*fork)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RepairRejected = new(
        @"\b(?:you\s+(?:cannot|can\s+not|can['’]t|are unable to|(?:have\s+)?fail(?:ed)? to)\s+repair|(?:cannot|can\s+not|can['’]t|may not)\s+be\s+repaired|this item is not repairable)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Base art names avoid routing an enchanted name containing an unrelated material or weapon word.
    private static readonly Regex OilRepairBaseArt = new(
        @"\b(?:bow|crossbow|longbow|shortbow|leather|bone)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Jewelry = new(
        @"\b(?:rings?(?!\s*mail)|bracelets?|earrings?|necklaces?|amulets?|chokers?|pendants?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Carpentry = new(
        @"\b(?:staff|stave|quarterstaff|club|shepherd['’]?s?\s+crook|crook)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Smithing = new(
        @"\b(?:plate\s*mail|platemail|plate|breastplate|ring\s*mail|chain\s*mail|bascinet|close helm|helmet|norse helm|sword|katana|kryss|cutlass|scimitar|axe|halberd|bardiche|spear|dagger|mace|maul|war hammer|war fork|dragon\s+(?:armor|armour|chest|helm|arms|legs|gloves|leggings|sleeves|gorget)|metal shield|heater shield|buckler)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Studded = new(@"\bstudded\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Cloth = new(
        @"\b(?:cloth|robe|shirt|pants|kilt|skirt|dress|tunic|cloak|doublet|sash|surcoat|jester suit|apron|bandana|cap|skullcap|bonnet|tricorne|hat)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Queue<Order> _queue = new();
    private readonly List<Order> _partiallyRepaired = new();
    private bool _secondPass;
    private int _durabilityBeforeRepair;
    private readonly Dictionary<Method, uint> _selectedTools = new();
    private Order _order;
    private Step _step;
    private uint _root;
    private long _deadline, _nextPropertyRequest;
    private uint? _repairCursor;
    private int _total, _repaired, _unconfirmedReturns;
    private string? _failure, _rejection;
    private readonly Dictionary<uint, string> _itemFailures = new();

    internal bool Running => _step != Step.Idle;
    internal string Status { get; private set; } = "";

    internal static Method Classify(string? name, ushort graphic = 0, string? displayName = null)
    {
        if (graphic is 0x0E87 or 0x0E88 or 0x26CE or 0x26CF || RequiresMendingOil.IsMatch(displayName ?? "") || RequiresMendingOil.IsMatch(name ?? ""))
            return Method.MendingOil;

        // The dragon armor variants share these base graphics even when the tile label is generic.
        if (graphic is >= 0x2641 and <= 0x2648 or 0x2657 or 0x2658)
            return Method.Blacksmithing;
        if (string.IsNullOrWhiteSpace(name))
            return Method.MendingOil;
        if (Studded.IsMatch(name))
            return Method.Tailoring;
        if (OilRepairBaseArt.IsMatch(name))
            return Method.MendingOil;
        if (Carpentry.IsMatch(name))
            return Method.Carpentry;
        if (Smithing.IsMatch(name))
            return Method.Blacksmithing;
        return Cloth.IsMatch(name) ? Method.Tailoring : Method.MendingOil;
    }

    internal static bool IsJewelry(string? tileName, Layer layer) =>
        layer is Layer.Ring or Layer.Bracelet or Layer.Earrings || Jewelry.IsMatch(tileName ?? "");

    internal static bool NeedsMaterialTarget(Method method) => method != Method.MendingOil;

    internal static bool IsInside(World world, Item item, uint container)
    {
        for (int depth = 0; depth < 32 && !item.IsDestroyed; depth++)
        {
            if (item.Container == container)
                return true;
            if (world.Items.Get(item.Container) is not { } parent)
                return false;
            item = parent;
        }

        return false;
    }

    internal static bool MatchesSupply(ushort graphic, Method method, bool tool) => (method, tool) switch
    {
        (Method.Blacksmithing, true) => BlacksmithTrainer.IsHammer(graphic),
        (Method.Blacksmithing, false) => graphic is >= 0x1BEF and <= 0x1BF5,
        (Method.Tailoring, true) => graphic == 0x0F9D,
        (Method.Tailoring, false) => graphic is 0x1067 or 0x1068 or 0x1078 or 0x1079,
        (Method.Carpentry, true) => graphic is 0x1028 or 0x1029,
        (Method.Carpentry, false) => graphic is >= 0x1BDD and <= 0x1BE2,
        (Method.MendingOil, true) => graphic == MendingOilGraphic,
        _ => false
    };

    internal static string ToolName(Method method) => method switch
    {
        Method.Blacksmithing => "blacksmith hammer",
        Method.Tailoring => "sewing kit",
        Method.Carpentry => "carpentry tool",
        Method.MendingOil => "mending oil",
        _ => "repair tool"
    };

    internal bool SelectTool(Method method, Item item)
    {
        if (!MatchesSupply(item.OriginalGraphic, method, tool: true) || !ToolInReach(item))
            return false;

        _selectedTools[method] = item.Serial;
        return true;
    }

    internal bool HasSelectedTool(Method method) =>
        _selectedTools.ContainsKey(method) && FindSupply(method, tool: true) != null;

    internal void UseAutomaticTools() => _selectedTools.Clear();

    internal bool HasMendingOil => FindSupply(Method.MendingOil, tool: true) != null;

    internal Method PreferredMethod(Method method, bool hasOil) =>
        hasOil && !_selectedTools.ContainsKey(method) ? Method.MendingOil : method;

    private bool ToolInReach(Item item)
    {
        if (world.Player is not { } player)
            return false;

        for (int depth = 0; depth < 32 && !item.IsDestroyed; depth++)
        {
            if (item.Container == player.Serial)
                return item.Layer != Layer.Bank;

            if (item.OnGround)
                return item.Distance <= 2 && Math.Abs(item.Z - player.Z) <= 16 && item.HasLineOfSightFrom(player);

            if (world.Items.Get(item.Container) is not { } parent ||
                (parent.OnGround && !parent.Opened))
                return false;

            item = parent;
        }

        return false;
    }

    private Item? FindSupply(Method method, bool tool)
    {
        if (world.Player?.Backpack is not { } pack)
            return null;

        if (method == Method.MendingOil)
            return tool ? world.Items.Values.FirstOrDefault(item => item is { IsDestroyed: false } &&
                item.Container == pack.Serial && MatchesSupply(item.OriginalGraphic, method, tool: true)) : null;

        if (!tool)
            return world.Items.Values.FirstOrDefault(item => MatchesSupply(item.OriginalGraphic, method, tool: false) &&
                IsInside(world, item, pack.Serial));

        if (_selectedTools.TryGetValue(method, out uint serial))
            return world.Items.Get(serial) is { } chosen && MatchesSupply(chosen.OriginalGraphic, method, tool: true) &&
                ToolInReach(chosen) ? chosen : null;

        return world.Items.Values.FirstOrDefault(item => MatchesSupply(item.OriginalGraphic, method, tool: true) &&
                   IsInside(world, item, pack.Serial))
               ?? world.Items.Values.FirstOrDefault(item => MatchesSupply(item.OriginalGraphic, method, tool: true) &&
                   ToolInReach(item));
    }

    private bool HasNearbyAnvil()
    {
        if (world.Player is not { } player)
            return false;

        for (int x = Math.Max(0, player.X - 1); x <= player.X + 1; x++)
            for (int y = Math.Max(0, player.Y - 1); y <= player.Y + 1; y++)
                for (GameObject anvil = world.Map.GetTile(x, y, false); anvil != null; anvil = anvil.TNext)
                    if ((anvil is Static || anvil is Item { OnGround: true }) &&
                        anvil.OriginalGraphic is 0x0FAF or 0x0FB0 && Math.Abs(anvil.Z - player.Z) <= 16)
                        return true;

        return false;
    }

    private string? FindMissingSupply(Method method) => MissingSupplies(method).FirstOrDefault();

    internal IEnumerable<string> MissingSupplies(Method method)
    {
        if (method == Method.Blacksmithing && !HasNearbyAnvil())
            yield return "nearby anvil";
        if (FindSupply(method, tool: true) == null)
            yield return method == Method.MendingOil ? "mending oil in the main backpack"
                : _selectedTools.ContainsKey(method) ? $"selected {ToolName(method)}" : ToolName(method);
        if (NeedsMaterialTarget(method) && FindSupply(method, tool: false) == null)
            yield return method switch
            {
                Method.Blacksmithing => "ingots",
                Method.Carpentry => "logs",
                _ => "hide"
            };
    }

    internal bool Start(uint root, IReadOnlyList<Order> orders)
    {
        if (Running || orders.Count == 0 || world.Player is not { IsDead: false } || TrainerSkillUser.CursorBusy(world))
        {
            Status = "Finish the current action before repairing.";
            return false;
        }

        _root = root;
        _queue.Clear();
        _partiallyRepaired.Clear();
        _secondPass = false;
        foreach (Order order in orders)
            _queue.Enqueue(order);
        _total = _queue.Count;
        _repaired = _unconfirmedReturns = 0;
        _itemFailures.Clear();
        EventSink.RawMessageReceived += OnMessage;
        Status = $"Repairing {_total} item(s)…";
        WaitFor(Step.Next, Environment.TickCount64);
        return true;
    }

    internal string? GetItemFailure(uint serial) => _itemFailures.GetValueOrDefault(serial);

    private static bool CanUseOrMove()
    {
        var hold = Client.Game.UO.GameCursor.ItemHold;
        return !GlobalActionCooldown.IsOnCooldown && !ObjectActionQueue.Instance.HasPendingMove &&
            !hold.Enabled && !hold.Dropped;
    }

    internal static bool IsRepairRejection(string? text) => text != null && RepairRejected.IsMatch(text);

    private void OnMessage(object? sender, MessageEventArgs args)
    {
        if (_step is Step.GearTarget or Step.MaterialTarget or Step.Result &&
            args.TextType == TextType.SYSTEM && IsRepairRejection(args.Text))
            _rejection = args.Text;
    }

    internal void Update()
    {
        long now = Environment.TickCount64;
        if (world.Player is not { IsDead: false, Backpack: { } pack })
        {
            Finish("The crafter's backpack is unavailable.");
            return;
        }

        if (_rejection is { } rejection)
        {
            ReturnItem(rejection, now);
            return;
        }

        Item? item = world.Items.Get(_order.Serial);
        switch (_step)
        {
            case Step.Next:
                if (_queue.Count == 0)
                {
                    StartSecondPass(pack);
                    if (_queue.Count == 0)
                        Finish(null);
                }
                else if (CanUseOrMove() && !TrainerSkillUser.CursorBusy(world))
                    BeginNext(pack, now);
                else if (now >= _deadline)
                    Finish("An item move or target cursor did not clear.");
                break;
            case Step.InBackpack:
                if (item?.Container == pack.Serial && CanUseOrMove() && !TrainerSkillUser.CursorBusy(world))
                {
                    if (_order.Method == Method.Blacksmithing && !HasNearbyAnvil())
                        ReturnItem("Stand next to an anvil for blacksmith repairs.", now);
                    else if (FindSupply(_order.Method, tool: true) is not { } tool)
                        ReturnItem($"The {ToolName(_order.Method)} is no longer available.", now);
                    else
                    {
                        WaitFor(Step.GearTarget, now);
                        GlobalActionCooldown.BeginCooldown();
                        GameActions.DoubleClick(world, tool.Serial, ignoreQueue: true);
                    }
                }
                else if (now >= _deadline)
                {
                    const string reason = "Could not prepare the gear in your backpack.";
                    if (item?.Container == pack.Serial)
                        ReturnItem(reason, now);
                    else
                        Skip(reason, now);
                }
                break;
            case Step.GearTarget:
            case Step.MaterialTarget:
                if (_repairCursor is uint cursorId)
                    AnswerCursor(cursorId, pack, now);
                else if (now >= _deadline)
                    ReturnItem(_step == Step.GearTarget ? "Gear target did not open." : "Material target did not open.", now);
                break;
            case Step.Result:
                DurabilityInfo? result = item?.Container == pack.Serial ? WorldDurability(item) : null;
                if (result is { Max: > 0 } durability && durability.Current >= durability.Max)
                {
                    _repaired++;
                    ReturnItem(null, now);
                }
                else if (_order.Method == Method.MendingOil && result is { Max: > 0 } improved && improved.Current > _durabilityBeforeRepair)
                {
                    if (!_secondPass)
                        _partiallyRepaired.Add(_order);
                    ReturnItem(null, now);
                }
                else if (now >= _deadline)
                    ReturnItem(_order.Method == Method.MendingOil
                        ? "The shard did not confirm a durability increase."
                        : "The shard did not confirm full durability.", now);
                else if (now >= _nextPropertyRequest)
                {
                    SharedStore.AddMegaCliLocRequest(_order.Serial);
                    _nextPropertyRequest = now + PropertyRefreshMs;
                }
                break;
            case Step.ReturnGear:
                if (item?.Container == _order.Container)
                    CompleteOrder(now);
                else if (item?.Container == pack.Serial && CanUseOrMove())
                    MoveBackToOriginalBag(item, pack, now);
                else if (now >= _deadline)
                    ReturnUnconfirmed(now);
                break;
            case Step.Returned:
                if (item?.Container == _order.Container)
                    CompleteOrder(now);
                else if (now >= _deadline)
                    ReturnUnconfirmed(now);
                break;
        }
    }

    private void StartSecondPass(Item pack)
    {
        if (_secondPass || _partiallyRepaired.Count == 0)
            return;

        _secondPass = true;
        foreach (Order order in _partiallyRepaired)
        {
            if (world.Items.Get(order.Serial) is not { IsDestroyed: false } item ||
                item.Container != order.Container || !IsInside(world, item, _root) ||
                !IsInside(world, item, pack.Serial) || WorldDurability(item) is not { Max: > 0 } durability)
                continue;

            if (durability.Current < durability.Max)
                _queue.Enqueue(order);
            else
                _repaired++;
        }

        _partiallyRepaired.Clear();
        if (_queue.Count > 0)
            Status = $"Second pass: repairing {_queue.Count} item(s)…";
    }

    private void BeginNext(Item pack, long now)
    {
        _order = _queue.Dequeue();
        _failure = null;
        if (world.Items.Get(_order.Serial) is not { IsDestroyed: false } item ||
            item.Container != _order.Container || !IsInside(world, item, _root) || !IsInside(world, item, pack.Serial))
        {
            Skip("The item moved out of the selected bag.", now);
            return;
        }

        if (IsJewelry(item.ItemData.Name, (Layer)item.ItemData.Layer) ||
            WorldDurability(item) is not { Max: > 0 } durability || durability.Current >= durability.Max)
        {
            WaitFor(Step.Next, now);
            return;
        }

        world.OPL.TryGetNameAndData(item.Serial, out string displayName, out _);
        Method craft = Classify(item.ItemData.Name, item.OriginalGraphic, displayName ?? item.OPLName ?? item.Name);
        _order = _order with { Method = PreferredMethod(craft, HasMendingOil) };
        _durabilityBeforeRepair = durability.Current;

        if (FindMissingSupply(_order.Method) is { } missing)
        {
            Skip($"Missing {missing}.", now);
            return;
        }

        if (!GameActions.PickUp(world, item.Serial, 0, 0, 1, skipQueue: true))
        {
            Skip("Could not pick up the gear.", now);
            return;
        }

        Status = _secondPass
            ? $"Second pass: {_queue.Count + 1} item(s) left…"
            : $"Repairing item {_total - _queue.Count} of {_total}…";
        GameActions.DropItem(item.Serial, 0xFFFF, 0xFFFF, 0, pack.Serial);
        WaitFor(Step.InBackpack, now);
    }

    private DurabilityInfo? WorldDurability(Item item) =>
        world.OPL.TryGetNameAndData(item.Serial, out _, out string data) && data != null
            ? DurabilityManager.ParseDurability(item.Serial, item.Container, data)
            : null;

    internal bool TryCursor(CursorTarget cursor, TargetType type, uint cursorId)
    {
        if (_step is not (Step.GearTarget or Step.MaterialTarget) || _repairCursor.HasValue ||
            Environment.TickCount64 >= _deadline || type == TargetType.Harmful ||
            !TargetManager.IsLiveServerCursor(cursor, type))
            return false;

        _repairCursor = cursorId;
        return true;
    }

    private void AnswerCursor(uint cursorId, Item pack, long now)
    {
        if (!world.TargetManager.IsCurrentServerCursor(cursorId))
        {
            ReturnItem("Repair targeting was interrupted.", now);
            return;
        }

        if (world.Items.Get(_order.Serial) is not { } item || item.Container != pack.Serial)
        {
            ReturnItem("The item moved before it could be repaired.", now);
            return;
        }

        if (_order.Method == Method.Blacksmithing && !HasNearbyAnvil())
        {
            ReturnItem("Stand next to an anvil for blacksmith repairs.", now);
            return;
        }

        bool gearTarget = _step == Step.GearTarget;
        bool needsMaterial = NeedsMaterialTarget(_order.Method);
        Item? material = needsMaterial ? FindSupply(_order.Method, tool: false) : null;
        if (needsMaterial && material == null)
        {
            ReturnItem("The repair material is no longer available.", now);
            return;
        }

        if (gearTarget && needsMaterial)
            WaitFor(Step.MaterialTarget, now);
        else
        {
            if (_order.Method == Method.MendingOil && WorldDurability(item) is { Max: > 0 } durability)
                _durabilityBeforeRepair = durability.Current;

            WaitFor(Step.Result, now);
            _nextPropertyRequest = now;
        }

        world.TargetManager.Target(gearTarget ? _order.Serial : material!.Serial);
    }

    private void ReturnItem(string? failure, long now)
    {
        if (_repairCursor is uint cursorId && world.TargetManager.IsCurrentServerCursor(cursorId))
            world.TargetManager.CancelTarget(preserveAutoTarget: true);

        _failure = failure;
        WaitFor(Step.ReturnGear, now);
    }

    private void MoveBackToOriginalBag(Item item, Item pack, long now)
    {
        if (world.Items.Get(_order.Container) is not { IsDestroyed: false } original ||
            !IsInside(world, original, pack.Serial) || (_order.Container != _root && !IsInside(world, original, _root)) ||
            !GameActions.PickUp(world, item.Serial, 0, 0, 1, skipQueue: true))
        {
            ReturnUnconfirmed(now);
            return;
        }

        GameActions.DropItem(item.Serial, _order.X, _order.Y, 0, _order.Container);
        WaitFor(Step.Returned, now);
    }

    private void ReturnUnconfirmed(long now)
    {
        _unconfirmedReturns++;
        CompleteOrder(now);
    }

    private void Skip(string reason, long now)
    {
        _failure = reason;
        CompleteOrder(now);
    }

    private void CompleteOrder(long now)
    {
        if (_failure != null)
            _itemFailures[_order.Serial] = _failure;

        WaitFor(Step.Next, now);
    }

    private void WaitFor(Step step, long now)
    {
        _step = step;
        _repairCursor = null;
        _rejection = null;
        _deadline = now + StepTimeoutMs;
    }

    internal void Stop()
    {
        EventSink.RawMessageReceived -= OnMessage;
        _step = Step.Idle;
        _queue.Clear();
    }

    private void Finish(string? reason)
    {
        Stop();
        Status = $"Fully repaired {_repaired} of {_total}.";
        if (_itemFailures.Count > 0)
            Status += $" Failed or skipped: {_itemFailures.Count}.";
        if (_unconfirmedReturns > 0)
            Status += $" Unconfirmed returns: {_unconfirmedReturns}.";
        if (reason != null)
            Status += $" {reason}";
    }
}
