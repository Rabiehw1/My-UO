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
    internal enum Method { Unknown, Blacksmithing, Tailoring, Carpentry }
    private enum Step { Idle, Next, InBackpack, GearTarget, MaterialTarget, Result, ReturnGear, Returned }
    private const int MoveSettleMs = 850;
    private const int TargetSettleMs = 1250;
    private const int RepairSettleMs = 1000;
    private const int StepTimeoutMs = 15000;

    internal readonly record struct Order(uint Serial, uint Container, int X, int Y, Method Method);

    // Base art names avoid routing an enchanted name containing an unrelated material or weapon word.
    private static readonly Regex Unsupported = new(
        @"\b(?:bow|crossbow|longbow|shortbow|leather|bone)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Carpentry = new(
        @"\b(?:staff|stave|quarterstaff|club|shepherd['’]?s?\s+crook|crook)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Smithing = new(
        @"\b(?:plate\s*mail|platemail|plate|breastplate|ring\s*mail|chain\s*mail|bascinet|close helm|helmet|norse helm|sword|katana|kryss|cutlass|scimitar|axe|halberd|bardiche|spear|dagger|mace|maul|war hammer|war fork|pitch\s*fork|dragon\s+(?:armor|armour|chest|helm|arms|legs|gloves|leggings|sleeves|gorget)|metal shield|heater shield|buckler)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Studded = new(@"\bstudded\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Cloth = new(
        @"\b(?:cloth|robe|shirt|pants|kilt|skirt|dress|tunic|cloak|doublet|sash|surcoat|jester suit|apron|bandana|cap|skullcap|bonnet|tricorne|hat)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Queue<Order> _queue = new();
    private readonly Dictionary<Method, uint> _selectedTools = new();
    private Order _order;
    private Step _step;
    private uint _root, _tool;
    private long _deadline, _nextPropertyRequest, _notBefore;
    private uint? _repairCursor;
    private int _total, _repaired;
    private string? _failure;

    internal bool Running => _step != Step.Idle;
    internal string Status { get; private set; } = "";

    internal static Method Classify(string? name, ushort graphic = 0)
    {
        // The dragon armor variants share these base graphics even when the tile label is generic.
        if (graphic is >= 0x2641 and <= 0x2648 or 0x2657 or 0x2658)
            return Method.Blacksmithing;
        if (string.IsNullOrWhiteSpace(name))
            return Method.Unknown;
        if (Studded.IsMatch(name))
            return Method.Tailoring;
        if (Unsupported.IsMatch(name))
            return Method.Unknown;
        if (Carpentry.IsMatch(name))
            return Method.Carpentry;
        if (Smithing.IsMatch(name))
            return Method.Blacksmithing;
        return Cloth.IsMatch(name) ? Method.Tailoring : Method.Unknown;
    }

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

    private static bool MatchesSupply(Item item, Method method, bool tool) => (method, tool) switch
    {
        (Method.Blacksmithing, true) => BlacksmithTrainer.IsHammer(item.OriginalGraphic),
        (Method.Blacksmithing, false) => item.OriginalGraphic is >= 0x1BEF and <= 0x1BF5,
        (Method.Tailoring, true) => item.OriginalGraphic == 0x0F9D,
        (Method.Tailoring, false) => item.OriginalGraphic is 0x1067 or 0x1068 or 0x1078 or 0x1079,
        (Method.Carpentry, true) => item.OriginalGraphic is 0x1028 or 0x1029,
        (Method.Carpentry, false) => item.OriginalGraphic is >= 0x1BDD and <= 0x1BE2,
        _ => false
    };

    internal static string ToolName(Method method) => method switch
    {
        Method.Blacksmithing => "blacksmith hammer",
        Method.Tailoring => "sewing kit",
        Method.Carpentry => "carpentry tool",
        _ => "repair tool"
    };

    internal bool SelectTool(Method method, Item item)
    {
        if (!MatchesSupply(item, method, tool: true) || !ToolInReach(item))
            return false;

        _selectedTools[method] = item.Serial;
        return true;
    }

    internal bool HasSelectedTool(Method method) =>
        _selectedTools.ContainsKey(method) && FindSupply(method, tool: true) != null;

    internal void UseAutomaticTools() => _selectedTools.Clear();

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

        if (!tool)
            return world.Items.Values.FirstOrDefault(item => MatchesSupply(item, method, tool: false) &&
                IsInside(world, item, pack.Serial));

        if (_selectedTools.TryGetValue(method, out uint serial))
            return world.Items.Get(serial) is { } chosen && MatchesSupply(chosen, method, tool: true) &&
                ToolInReach(chosen) ? chosen : null;

        return world.Items.Values.FirstOrDefault(item => MatchesSupply(item, method, tool: true) &&
                   IsInside(world, item, pack.Serial))
               ?? world.Items.Values.FirstOrDefault(item => MatchesSupply(item, method, tool: true) &&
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
            yield return _selectedTools.ContainsKey(method) ? $"selected {ToolName(method)}" : ToolName(method);
        if (FindSupply(method, tool: false) == null)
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
        foreach (Order order in orders)
            _queue.Enqueue(order);
        _total = _queue.Count;
        _repaired = 0;
        _failure = null;
        Status = $"Repairing {_total} item(s)…";
        WaitFor(Step.Next, Environment.TickCount64);
        return true;
    }

    internal void Update()
    {
        long now = Environment.TickCount64;
        if (world.Player is not { IsDead: false, Backpack: { } pack })
        {
            Finish("The crafter's backpack is unavailable.");
            return;
        }

        Item? item = world.Items.Get(_order.Serial);
        switch (_step)
        {
            case Step.Next:
                if (now >= _notBefore)
                    BeginNext(pack, now);
                break;
            case Step.InBackpack:
                if (item?.Container == pack.Serial && now >= _notBefore)
                {
                    if (TrainerSkillUser.CursorBusy(world))
                        ReturnItem("A targeting cursor was already active.", now);
                    else if (_order.Method == Method.Blacksmithing && !HasNearbyAnvil())
                        ReturnItem("Stand next to an anvil for blacksmith repairs.", now);
                    else if (world.Items.Get(_tool) is not { } tool || !MatchesSupply(tool, _order.Method, tool: true) || !ToolInReach(tool))
                        ReturnItem("The repair tool is no longer available.", now);
                    else
                    {
                        WaitFor(Step.GearTarget, now, TargetSettleMs);
                        GameActions.DoubleClick(world, _tool, ignoreQueue: true);
                    }
                }
                else if (now >= _deadline)
                    Finish("Could not move the item into your backpack.");
                break;
            case Step.GearTarget:
            case Step.MaterialTarget:
                if (now >= _deadline)
                {
                    string missingCursor = _step == Step.GearTarget ? "Gear target did not open." : "Material target did not open.";
                    if (_repairCursor is uint id && world.TargetManager.IsCurrentServerCursor(id))
                        world.TargetManager.CancelTarget(preserveAutoTarget: true);
                    ReturnItem(missingCursor, now);
                }
                else if (_repairCursor is uint cursorId && now >= _notBefore)
                    AnswerCursor(cursorId, pack, now);
                break;
            case Step.Result:
                if (now >= _notBefore && item?.Container == pack.Serial && WorldDurability(item) is { Max: > 0 } durability && durability.Current >= durability.Max)
                {
                    _repaired++;
                    ReturnItem(null, now);
                }
                else if (now >= _deadline)
                    ReturnItem("The shard did not confirm full durability.", now);
                else if (now >= _nextPropertyRequest)
                {
                    SharedStore.AddMegaCliLocRequest(_order.Serial);
                    _nextPropertyRequest = now + 700;
                }
                break;
            case Step.ReturnGear:
                if (now >= _notBefore)
                    MoveBackToOriginalBag(now);
                break;
            case Step.Returned:
                if (item?.Container == _order.Container && now >= _notBefore)
                {
                    if (_failure != null)
                        Finish(_failure);
                    else
                        WaitFor(Step.Next, now);
                }
                else if (now >= _deadline)
                    Finish("Could not confirm the item returned to its original bag. Check your backpack.");
                break;
        }
    }

    private void BeginNext(Item pack, long now)
    {
        if (!_queue.TryDequeue(out _order))
        {
            Finish(null);
            return;
        }

        if (world.Items.Get(_order.Serial) is not { IsDestroyed: false } item ||
            item.Container != _order.Container || !IsInside(world, item, _root) || !IsInside(world, item, pack.Serial))
        {
            Finish("An item moved out of the selected bag.");
            return;
        }

        if (WorldDurability(item) is not { Max: > 0 } durability)
        {
            Finish("An item's durability is unavailable.");
            return;
        }

        if (durability.Current >= durability.Max)
        {
            _step = Step.Next;
            return;
        }

        if (FindMissingSupply(_order.Method) is { } missing)
        {
            Finish($"Missing {missing}.");
            return;
        }

        _tool = FindSupply(_order.Method, tool: true)!.Serial;
        if (!GameActions.PickUp(world, item.Serial, 0, 0, 1, skipQueue: true))
        {
            Finish("Could not pick up the gear.");
            return;
        }

        Status = $"Repairing item {_total - _queue.Count} of {_total}…";
        GameActions.DropItem(item.Serial, 0xFFFF, 0xFFFF, 0, pack.Serial);
        WaitFor(Step.InBackpack, now, MoveSettleMs);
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
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            Finish("The item moved before it could be repaired.");
            return;
        }

        if (_order.Method == Method.Blacksmithing && !HasNearbyAnvil())
        {
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            ReturnItem("Stand next to an anvil for blacksmith repairs.", now);
            return;
        }

        if (FindSupply(_order.Method, tool: false) is not { } material)
        {
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            ReturnItem("The repair material is no longer available.", now);
            return;
        }

        if (_step == Step.GearTarget)
        {
            WaitFor(Step.MaterialTarget, now, TargetSettleMs);
            world.TargetManager.Target(_order.Serial);
        }
        else
        {
            WaitFor(Step.Result, now, RepairSettleMs);
            _nextPropertyRequest = now + 700;
            world.TargetManager.Target(material.Serial);
        }
    }

    private void ReturnItem(string? failure, long now)
    {
        _failure = failure;
        WaitFor(Step.ReturnGear, now, MoveSettleMs);
    }

    private void MoveBackToOriginalBag(long now)
    {
        if (world.Player.Backpack is not { } pack || world.Items.Get(_order.Serial) is not { } item ||
            world.Items.Get(_order.Container) is not { IsDestroyed: false } original ||
            !IsInside(world, original, pack.Serial) || (_order.Container != _root && !IsInside(world, original, _root)) ||
            item.Container != pack.Serial || !GameActions.PickUp(world, item.Serial, 0, 0, 1, skipQueue: true))
        {
            Finish("Could not return the gear to its original bag. Check your backpack.");
            return;
        }

        GameActions.DropItem(item.Serial, _order.X, _order.Y, 0, _order.Container);
        WaitFor(Step.Returned, now, MoveSettleMs);
    }

    private void WaitFor(Step step, long now, int settleMs = 0)
    {
        _step = step;
        _repairCursor = null;
        _notBefore = now + settleMs;
        _deadline = _notBefore + StepTimeoutMs;
    }

    private void Finish(string? reason)
    {
        _step = Step.Idle;
        _queue.Clear();
        Status = $"Repaired {_repaired} of {_total}." + (reason == null ? "" : $" {reason}");
    }
}
