#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Game.UI.Gumps;
using ClassicUO.IO;
using ClassicUO.Network;
using ClassicUO.Utility.Logging;

namespace ClassicUO.Game.Managers.Trainer;

internal static class BlacksmithTrainer
{
    internal sealed record Recipe(int Minimum, string Name, int Ingots);
    // Zulu Hotel Omega Info Vault: Blacksmithy (iron recipes).
    private static readonly Recipe[] Plate =
    [
        new(11, "Female Breastplate", 25), new(66, "Platemail Gorget", 10),
        new(69, "Platemail Gloves", 12), new(72, "Plate Helm", 15),
        new(76, "Platemail Arms", 18), new(79, "Platemail Legs", 20), new(85, "Breastplate", 25)
    ];
    // Measured breastplate minimums from the shard's crafting menu, keyed by ingot hue.
    private const int TrainingMargin = 7;
    private static readonly Dictionary<ushort, int> BreastplateMinimums = new()
    {
        [0x0000] = 85,
        [0x04C7] = 86,
        [0x046E] = 88,
        [0x045E] = 90,
        [0x0480] = 91,
        [0x0451] = 93,
        [0x03EA] = 95,
        [0x0457] = 96,
        [0x03E9] = 98,
        [0x046B] = 100,
        [0x0602] = 101,
        [0x017F] = 103,
        [0x0483] = 105,
        [0x0852] = 106,
        [0x0455] = 108,
        [0x04B9] = 110,
        [0x0279] = 111,
        [0x06B8] = 113,
        [0x0482] = 115,
        [0x0487] = 116,
        [0x04DF] = 117,
        [0x0486] = 117,
        [0x049E] = 118,
        [0x0499] = 119,
        [0x049C] = 121,
        [0x0500] = 122,
        [0x048B] = 123,
        [0x0492] = 124,
        [0x049F] = 125,
        [0x0501] = 126,
        [0x0494] = 128,
        [0x0498] = 131,
        [0x0488] = 135,
    };

    private static readonly Dictionary<ushort, string> BetaMetalNames = new()
    {
        [0x0000] = "Iron",
        [0x04C7] = "Spike",
        [0x046E] = "Fruity",
        [0x045E] = "Bronze",
        [0x0480] = "Icerock",
        [0x0451] = "Blackdwarf",
        [0x03EA] = "Dull Copper",
        [0x0457] = "Platinum",
        [0x03E9] = "Silverrock",
        [0x046B] = "Darkpagan",
        [0x0602] = "Orichalcum",
        [0x017F] = "Mystic",
        [0x0483] = "Spectral",
        [0x0852] = "Oldbritain",
        [0x0455] = "Onyx",
        [0x04B9] = "Redelven",
        [0x0279] = "Undead",
        [0x06B8] = "Pyrite",
        [0x0482] = "Virginity",
        [0x0487] = "Malachite",
        [0x04DF] = "Azurite",
        [0x0486] = "Lavarock",
        [0x049E] = "Dripstone",
        [0x0499] = "Executor",
        [0x049C] = "Peachblue",
        [0x0500] = "Destruction",
        [0x048B] = "Anra",
        [0x0492] = "Crystal",
        [0x049F] = "Doom",
        [0x0501] = "Goddess",
        [0x0494] = "Dark Sable Ruby",
        [0x0498] = "Radiant Nimbus Diamond",
        [0x0488] = "New Zulu",
    };

    private enum BetaStep { Armor, Plate, OpenMaterials, SelectMaterial, Craft }
    private static bool _beta;
    private const int BetaReplyDelayMs = 500;
    private static BetaStep _betaStep;
    private static long _betaReplyAt;
    internal readonly record struct BetaButton(int X, int Y, int Page, int Id, bool Replies, int ToPage);
    private static World? _betaWorld;
    private static Gump? _betaGump;
    private static Gump? _betaBeforeHammer;
    private static Gump? _betaMaterialGump;
    private static BetaButton[] _betaButtons = [];
    private static string? _betaLastGump;
    private static readonly Dictionary<int, string> SeenBetaPages = new();
    private static int _betaSkill, _betaPage, _bestBetaPage, _bestBetaRank;
    private static bool _returningToBetaMaterial;
    private sealed record BetaStock(uint Tool, ushort Hue, int SkillTier, int Attempts);
    private static BetaStock? _betaStock;
    private static bool _reuseBetaMaterial;

    private static readonly Dictionary<string, ushort> BetaMetalHues = BetaMetalNames.ToDictionary(
        entry => entry.Value, entry => entry.Key, StringComparer.OrdinalIgnoreCase);
    private static Recipe? _pending;

    internal static bool UsesBetaGump(World world) =>
        string.Equals(world.ServerName?.Trim(), "Zuluhotel Omega Beta", StringComparison.OrdinalIgnoreCase) ||
        (Settings.GlobalSettings is { Port: 5004 } settings &&
         string.Equals(settings.IP?.Trim(), "zuluhotelomega.dynu.net", StringComparison.OrdinalIgnoreCase));
    private static long _deadline, _cursorRequest;
    private static uint _stack, _tool;
    private static int _categoryDepth;
    private static string? _warning;

    private enum Recovery { None, AwaitPiece, TargetPiece, TargetForge, AwaitIngots }
    private static Recovery _recovery;
    private static readonly HashSet<uint> ExistingPieces = new();
    private static uint _piece, _bag;
    private static ushort _metalHue, _outputGraphic;
    private static int _stockBefore, _stockAfterCraft;
    private static long _nextCheck;

    internal static Recipe? SelectRecipe(int skillFixed) => Array.FindLast(Plate, r => skillFixed >= 10 * r.Minimum);

    internal static int MetalRank(int skillFixed, ushort hue)
    {
        // Iron is used for the early plate recipes and remains a fallback for breastplates.
        if (hue == 0)
            return BreastplateMinimums[0];

        return BreastplateMinimums.TryGetValue(hue, out int minimum) &&
            skillFixed >= (minimum + TrainingMargin) * 10 ? minimum : -1;
    }

    internal static void Reset() => Reset(keepBetaStock: false);

    private static void Reset(bool keepBetaStock)
    {
        if (!keepBetaStock)
            _betaStock = null;
        _reuseBetaMaterial = false;
        if (!_beta && _pending != null && TargetManager.NextAutoTarget.TargetSerial == _stack &&
            TargetManager.NextAutoTarget.RequestId == _cursorRequest)
            TargetManager.NextAutoTarget.Clear();
        ExistingPieces.Clear();
        SeenBetaPages.Clear();
        StopWatchingBetaGumps();
        _betaLastGump = null;
        _beta = false;
        _recovery = Recovery.None;
        _pending = null;
        _warning = null;
    }

    internal static bool Waiting(World world)
    {
        if (_pending == null)
            return false;
        if (world.Player is not { IsDead: false } || ProfileManager.CurrentProfile?.Trainer.Selected.Contains("blacksmithy") != true)
            Reset();
        else if (Time.Ticks >= _deadline)
        {
            if (_beta && _recovery == Recovery.None)
                Log.Warn($"Beta Blacksmithy timed out at {_betaStep}. Last gump: {_betaLastGump ?? "none"}.");
            DropAttempt(world, _recovery == Recovery.None ? "trainer_smith_timeout" : "trainer_smith_recovery_retry");
        }
        else if (_recovery != Recovery.None && Time.Ticks >= _nextCheck)
        {
            _nextCheck = Time.Ticks + 200;
            UpdateRecovery(world);
        }
        else if (_beta && _recovery == Recovery.None)
            AdvanceBetaGump(world);
        return _pending != null;
    }

    internal static bool IsHammer(ushort graphic) => graphic is 0x13E3 or 0x13E4;
    internal static bool IsTongs(ushort graphic) => graphic is 0x0FBB or 0x0FBC;

    internal static bool Use(World world, uint toolSerial)
    {
        var player = world.Player!;
        if (player.IsDead)
            return false;
        var skill = player.Skills == null ? null : Array.Find(player.Skills, s => s?.Index == 7); // UO Blacksmithy skill ID.
        int value = skill?.ValueFixed ?? 0;
        bool beta = UsesBetaGump(world);
        var recipe = beta ? Plate[^1] : SelectRecipe(value);
        if (beta && value < Plate[^1].Minimum * 10)
            return Warn(world, "trainer_smith_beta_min");
        if (recipe == null)
            return Warn(world, "trainer_smith_min");
        var bag = player.Backpack;
        var tool = world.Items.Get(toolSerial);
        if (bag == null || tool == null || (tool.Container != player.Serial && tool.BackpackOrRootContainer != bag.Serial)
            || !IsHammer(tool.Graphic))
            return Warn(world, "trainer_smith_tool");

        var tongs = world.Items.Get(ProfileManager.CurrentProfile.Trainer.SmeltTool);
        if (tongs == null || !IsTongs(tongs.Graphic) || (tongs.Container != player.Serial && tongs.BackpackOrRootContainer != bag.Serial))
            return Warn(world, "trainer_smith_tongs");

        if (NearbyForge(world) == null)
            return Warn(world, "trainer_smith_forge");

        Item? best = null;
        if (!beta)
        {
            int highest = -1;
            foreach (Item item in world.Items.Values)
            {
                if (!IsIngotInBag(item, bag.Serial) || item.Amount < recipe.Ingots)
                    continue;
                int rank = MetalRank(value, item.Hue);
                if (rank < 0 || rank < highest || (rank == highest && best != null && item.Amount <= best.Amount))
                    continue;

                best = item;
                highest = rank;
            }
            if (best == null)
                return Warn(world, "trainer_smith_stock");
        }
        if (beta && UIManager.Gumps.OfType<Gump>().Any(gump => IsBetaGump(world, gump) &&
            gump.FindControls<Button>().Any(button => button.ButtonID is 910008 or 5141 or 900010 or 900005)))
            return Warn(world, "trainer_smith_beta_open");

        _warning = null;
        _pending = recipe;
        _tool = toolSerial;
        _stack = best?.Serial ?? 0;
        _metalHue = best?.Hue ?? 0;
        _bag = bag.Serial;
        _categoryDepth = 0;
        _deadline = Time.Ticks + 5000;
        _beta = beta;
        _betaStep = BetaStep.Armor;
        if (beta)
        {
            _betaSkill = value;
            _reuseBetaMaterial = _betaStock is { Attempts: > 0 } stock &&
                stock.Tool == toolSerial && stock.SkillTier == HighestEligibleBetaRank(value);
            if (_reuseBetaMaterial)
                _metalHue = _betaStock!.Hue;
            else
                _betaStock = null;
            _betaPage = 0;
            _bestBetaRank = -1;
            _returningToBetaMaterial = false;
            _betaWorld = world;
            _betaBeforeHammer = UIManager.GetGumpServer(player.LastGumpID);
            world.ServerGumpReceived += ObserveBetaGump;
        }
        else
        {
            TargetManager.SetAutoTarget(_stack, TargetType.Neutral, true, 3000, typeof(BlacksmithTrainer));
            _cursorRequest = TargetManager.NextAutoTarget.RequestId;
        }
        GameActions.DoubleClick(world, toolSerial, ignoreQueue: beta);
        return true;
    }

    private static bool IsBetaGump(World world, Gump gump) =>
        gump.World == world && gump.IsFromServer && !gump.IsDisposed;

    private static void StopWatchingBetaGumps()
    {
        if (_betaWorld != null)
            _betaWorld.ServerGumpReceived -= ObserveBetaGump;
        _betaWorld = null;
        _betaGump = null;
        _betaBeforeHammer = null;
        _betaMaterialGump = null;
        _betaButtons = [];
        _betaReplyAt = 0;
    }

    private static void ObserveBetaGump(Gump gump, string[] text)
    {
        if (_betaWorld is not { } world || !IsBetaGump(world, gump))
            return;

        if (ReferenceEquals(gump, _betaBeforeHammer))
            _betaBeforeHammer = null;

        if (_betaStep != BetaStep.SelectMaterial)
            return;

        // The chooser needs its layout to resolve the skill-selected material's button.
        if (!text.Any(line => line?.Contains("Choose a Material", StringComparison.OrdinalIgnoreCase) == true ||
                              line?.Contains(" Ingot", StringComparison.OrdinalIgnoreCase) == true))
            return;

        int layoutStart = text.Sum(line => line?.Length ?? 0) + Math.Max(0, text.Length - 1);
        _betaButtons = ReadBetaButtons(gump.PacketGumpText[layoutStart..]).ToArray();
        _betaMaterialGump = gump;
    }

    internal static IEnumerable<BetaButton> ReadBetaButtons(string layout)
    {
        int page = 0;
        foreach (string command in layout.Split('\n'))
        {
            string[] parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2 && parts[0].Equals("page", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(parts[1], out int nextPage))
                page = nextPage;
            else if (parts.Length >= 8 && (parts[0].Equals("button", StringComparison.OrdinalIgnoreCase) ||
                         parts[0].Equals("buttontileart", StringComparison.OrdinalIgnoreCase)) &&
                     int.TryParse(parts[1], out int x) && int.TryParse(parts[2], out int y) &&
                     int.TryParse(parts[5], out int action) && int.TryParse(parts[6], out int destination) &&
                     int.TryParse(parts[7], out int id))
                yield return new BetaButton(x, y, page, id, action != 0, destination);
        }
    }

    private static int ExpectedBetaButton() => _betaStep switch
    {
        BetaStep.Armor => 910008,
        BetaStep.Plate => 5141,
        BetaStep.OpenMaterials => 900010,
        BetaStep.Craft => 900005,
        _ => 0
    };

    private static void AdvanceBetaGump(World world)
    {
        // Same source as HasGump() and ReplyGump() with no explicit gump ID.
        Gump? gump = UIManager.GetGumpServer(world.Player!.LastGumpID);
        if (gump == null || !IsBetaGump(world, gump) || ReferenceEquals(gump, _betaBeforeHammer))
            return;

        if (!ReferenceEquals(gump, _betaGump))
        {
            _betaGump = gump;
            _betaLastGump = $"0x{gump.ServerSerial:X8}";
            _betaReplyAt = Time.Ticks + BetaReplyDelayMs;
        }
        if (Time.Ticks < _betaReplyAt)
            return;

        if (_betaStep == BetaStep.SelectMaterial)
        {
            if (ReferenceEquals(gump, _betaMaterialGump))
                SelectBetaMaterial(world, gump);
            return;
        }

        int button = ExpectedBetaButton();
        if (_betaStep == BetaStep.Craft)
        {
            if (_betaStock is { } stock)
                _betaStock = stock with { Attempts = stock.Attempts - 1 };
            BeginOutputWait(world, 0);
        }
        else
        {
            _betaStep++;
            _deadline = Time.Ticks + 5000;
        }

        ReplyBeta(world, gump, button);
        if (_recovery != Recovery.None)
            StopWatchingBetaGumps();
    }

    private static void SelectBetaMaterial(World world, Gump gump)
    {
        var labels = gump.Children.OfType<Control>()
            .Where(control => !control.IsDisposed && (control.Page == 0 || control.Page == Math.Max(gump.ActivePage, 1)))
            .Select(control => (Control: control, Text: control switch
            {
                Label label => label.Text,
                HtmlControl html => html.Text,
                _ => ""
            }))
            .Where(label => !string.IsNullOrWhiteSpace(label.Text))
            .Select(label => (label.Control, Text: System.Text.RegularExpressions.Regex.Replace(label.Text, "<[^>]*>", "").Trim()))
            .OrderBy(label => label.Control.Y)
            .ToArray();
        var next = labels.FirstOrDefault(label => label.Text.Equals("Next Page", StringComparison.OrdinalIgnoreCase));
        var previous = labels.FirstOrDefault(label => label.Text.Equals("Previous Page", StringComparison.OrdinalIgnoreCase));
        string[] rows = labels.Select(label => label.Text)
            .Where(text => text.Contains(" Ingot", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (rows.Length == 0 && next.Control == null && previous.Control == null &&
            !labels.Any(label => label.Text.Equals("Choose a Material", StringComparison.OrdinalIgnoreCase)))
            return;

        string pageIdentity = string.Join("\n", rows);
        if (!_returningToBetaMaterial)
        {
            if (SeenBetaPages.Count >= 16 || SeenBetaPages.ContainsValue(pageIdentity))
            {
                DropAttempt(world, "trainer_smith_beta_material");
                return;
            }
            SeenBetaPages[_betaPage] = pageIdentity;

            // The shard resets the selected material after a craft. Re-select the cached
            // metal as soon as its row appears, while still reading the current button ID.
            if (_reuseBetaMaterial && _betaStock is { } cached &&
                TrySelectBetaMaterial(world, gump, labels, cached.Hue, cached.Attempts))
                return;

            var available = BestBetaMaterial(_betaSkill, _pending!.Ingots, rows);
            if (available is { } candidate && candidate.Rank > _bestBetaRank)
            {
                _bestBetaRank = candidate.Rank;
                _bestBetaPage = _betaPage;
                _metalHue = candidate.Hue;
            }

            if (next.Control != null)
            {
                NavigateBetaMaterials(world, gump, next.Control, 1);
                return;
            }
            if (_bestBetaRank < 0)
            {
                DropAttempt(world, "trainer_smith_beta_stock");
                return;
            }
            _returningToBetaMaterial = true;
            _reuseBetaMaterial = false;
            _betaStock = null;
        }

        if (!SeenBetaPages.TryGetValue(_betaPage, out string? scannedPage) || scannedPage != pageIdentity)
        {
            DropAttempt(world, "trainer_smith_beta_material");
            return;
        }

        if (_betaPage > _bestBetaPage)
        {
            NavigateBetaMaterials(world, gump, previous.Control, -1);
            return;
        }

        if (!TrySelectBetaMaterial(world, gump, labels, _metalHue, int.MaxValue))
            DropAttempt(world, "trainer_smith_beta_material");
    }

    private static bool TrySelectBetaMaterial(World world, Gump gump, IEnumerable<(Control Control, string Text)> labels,
        ushort hue, int attemptLimit)
    {
        foreach (var label in labels)
        {
            if (ReadBetaMaterial(label.Text, _pending!.Ingots) is not { } selected || selected.Hue != hue ||
                MatchingBetaButton(gump, label.Control) is not { Replies: true } materialButton)
                continue;

            _metalHue = hue;
            _betaStock = new BetaStock(_tool, hue, HighestEligibleBetaRank(_betaSkill), Math.Min(selected.Attempts, attemptLimit));
            _betaStep = BetaStep.Craft;
            _deadline = Time.Ticks + 5000;
            ReplyBeta(world, gump, materialButton.Id);
            return true;
        }

        return false;
    }

    internal static (ushort Hue, int Rank, int Attempts)? BestBetaMaterial(int skill, int ingots, IEnumerable<string> rows)
    {
        (ushort Hue, int Rank, int Attempts)? best = null;
        foreach (string row in rows)
        {
            if (ReadBetaMaterial(row, ingots) is not { } material)
                continue;

            int rank = MetalRank(skill, material.Hue);
            if (rank >= 0 && (best == null || rank > best.Value.Rank))
                best = (material.Hue, rank, material.Attempts);
        }
        return best;
    }

    internal static int HighestEligibleBetaRank(int skill) => BetaMetalNames.Keys.Max(hue => MetalRank(skill, hue));

    private static (ushort Hue, int Attempts)? ReadBetaMaterial(string label, int ingots)
    {
        int suffix = label.IndexOf(" Ingot", StringComparison.OrdinalIgnoreCase);
        if (suffix <= 0 || !BetaMetalHues.TryGetValue(label[..suffix].Trim(), out ushort hue))
            return null;

        int start = label.IndexOf('(', suffix);
        if (start < 0)
            return (hue, 1);

        int end = label.IndexOf(')', start + 1);
        return end > start && int.TryParse(label[(start + 1)..end].Replace(",", ""), out int count) && count >= ingots
            ? (hue, count / ingots) : null;
    }

    private static void NavigateBetaMaterials(World world, Gump gump, Control? label, int direction)
    {
        if (label == null || MatchingBetaButton(gump, label) is not { } pageButton)
        {
            DropAttempt(world, "trainer_smith_beta_material");
            return;
        }

        _betaPage += direction;
        _deadline = Time.Ticks + 5000;
        if (pageButton.Replies)
            ReplyBeta(world, gump, pageButton.Id);
        else
        {
            gump.ChangePage(pageButton.ToPage);
            _betaReplyAt = Time.Ticks + BetaReplyDelayMs;
        }
    }

    private static BetaButton? MatchingBetaButton(Gump gump, Control label)
    {
        double scale = ProfileManager.CurrentProfile?.ServerGumpScale ?? 1;
        double x = label.X / scale, y = label.Y / scale;
        return _betaButtons.Where(button => (button.Page == 0 || button.Page == Math.Max(gump.ActivePage, 1)) &&
                 button.X < x && x - button.X <= 65 && Math.Abs(button.Y - y) <= 10)
            .OrderBy(button => Math.Abs(button.Y - y) * 65 + x - button.X)
            .Select(button => (BetaButton?)button).FirstOrDefault();
    }

    private static void ReplyBeta(World world, Gump gump, int button)
    {
        _betaGump = null;
        _betaMaterialGump = null;
        _betaButtons = [];
        Log.TraceDebug($"Beta Blacksmithy replying to gump 0x{gump.ServerSerial:X8}, sender 0x{gump.LocalSerial:X8}, button {button}.");
        GameActions.ReplyGump(world, gump.LocalSerial, gump.ServerSerial, button, [], []);
        gump.Dispose();
    }

    private static void BeginOutputWait(World world, ushort graphic)
    {
        _outputGraphic = graphic;
        foreach (var item in world.Items.Values)
            if (IsPlate(_pending!.Name, item.Graphic, graphic))
                ExistingPieces.Add(item.Serial);

        if (!_beta)
            _stockBefore = CountMetal(world);
        _recovery = Recovery.AwaitPiece;
        _deadline = Time.Ticks + 15000;
        _nextCheck = Time.Ticks + 350;
    }

    // Inspect a copy so menus we don't own still open normally.
    internal static bool TryMenu(World world, uint serial, ushort id, string title, int count, StackDataReader entries)
    {
        if (_beta || _recovery != Recovery.None || !Waiting(world) || _pending == null ||
            (TargetManager.NextAutoTarget.IsSet && TargetManager.NextAutoTarget.TargetSerial == _stack))
            return false;
        bool smith = serial == _tool || serial == _stack ||
            title.Contains("smith", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("plate", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("armor", StringComparison.OrdinalIgnoreCase) ||
            title.Contains("armour", StringComparison.OrdinalIgnoreCase);
        bool makePrompt = title.Trim().Equals("What would you like to make?", StringComparison.OrdinalIgnoreCase);
        if (!smith && !(makePrompt && _categoryDepth is 0 or 2))
            return false;
        int best = 0, index = 0;
        ushort graphic = 0, hue = 0;
        bool gray = false;
        for (int i = 1; i <= count; i++)
        {
            ushort g = entries.ReadUInt16BE(), h = entries.ReadUInt16BE();
            if (i == 1)
                gray = g == 0;
            string label = entries.ReadASCII(entries.ReadUInt8()).Trim().ToLowerInvariant();
            int rank = IsRecipeLabel(_pending.Name, label) ? 3 :
                label is "platemail" or "plate mail" or "plate armor" ? 2 :
                label is "armor" or "armour" or "armors" or "armours" ? 1 : 0;
            if (makePrompt && rank != (_categoryDepth == 0 ? 1 : 3))
                continue;
            if (rank <= best)
                continue;
            (best, index, graphic, hue) = (rank, i, g, h);
        }
        if (best == 0 || (best < 3 && ++_categoryDepth > 2))
            return false;
        if (best == 3)
            BeginOutputWait(world, graphic);
        if (gray)
            AsyncNetClient.Socket.Send_GrayMenuResponse(serial, id, (ushort)index);
        else
            AsyncNetClient.Socket.Send_MenuResponse(serial, id, index, graphic, hue);
        return true;
    }

    internal static bool IsPlate(string recipe, ushort graphic, ushort menuGraphic) =>
        (menuGraphic != 0 && graphic == menuGraphic) || recipe switch
        {
            "Female Breastplate" => graphic is 0x1C04 or 0x1C05,
            "Platemail Gorget" => graphic == 0x1413,
            "Platemail Gloves" => graphic is 0x1414 or 0x1418,
            "Plate Helm" => graphic is 0x1412 or 0x1419,
            "Platemail Arms" => graphic is 0x1410 or 0x1417,
            "Platemail Legs" => graphic is 0x1411 or 0x141A,
            "Breastplate" => graphic is 0x1415 or 0x1416,
            _ => false
        };

    private static bool IsIngotInBag(Item item, uint bag) =>
        item.Graphic is >= 0x1BEF and <= 0x1BF5 && item.BackpackOrRootContainer == bag;

    private static int CountMetal(World world)
    {
        int amount = 0;
        foreach (var item in world.Items.Values)
            if (IsIngotInBag(item, _bag) && item.Hue == _metalHue)
                amount += item.Amount;
        return amount;
    }

    private static bool MatchesOutput(Item item) => _pending != null && item.Container == _bag &&
        (item.Hue == _metalHue || (_beta && item.Hue == 0)) &&
        !ExistingPieces.Contains(item.Serial) && IsPlate(_pending.Name, item.Graphic, _outputGraphic);

    private static GameObject? NearbyForge(World world)
    {
        var player = world.Player!;
        uint selected = ProfileManager.CurrentProfile.Trainer.Forge;
        if (selected != 0)
            return world.Items.Get(selected) is { OnGround: true, Distance: <= 2 } forge && Math.Abs(forge.Z - player.Z) <= 16 ? forge : null;
        GameObject? closest = null;
        for (int x = Math.Max(0, player.X - 2); x <= player.X + 2; x++)
            for (int y = Math.Max(0, player.Y - 2); y <= player.Y + 2; y++)
                for (var obj = world.Map.GetTile(x, y, false); obj != null; obj = obj.TNext)
                    if ((obj is Static || obj is Item { OnGround: true }) &&
                        (obj.Graphic == 0x0FB1 || obj.Graphic is >= 0x197A and <= 0x19A9) &&
                        Math.Abs(obj.Z - player.Z) <= 16 && (closest == null || obj.Distance < closest.Distance))
                        closest = obj;
        return closest;
    }

    private static void UpdateRecovery(World world)
    {
        if (_recovery == Recovery.AwaitIngots)
        {
            if (world.Items.Get(_piece) == null && (_beta || CountMetal(world) > _stockAfterCraft))
                Reset(keepBetaStock: _beta);
            return;
        }
        if (_recovery != Recovery.AwaitPiece || TrainerSkillUser.CursorBusy(world))
            return;
        Item? piece = null;
        foreach (var item in world.Items.Values)
        {
            if (!MatchesOutput(item))
                continue;
            if (piece != null)
            {
                DropAttempt(world, "trainer_smith_ambiguous");
                return;
            }
            piece = item;
        }
        if (piece == null)
            return;
        if (!_beta)
        {
            _stockAfterCraft = CountMetal(world);
            if (_stockAfterCraft > _stockBefore - _pending!.Ingots)
                return;
        }
        TryBeginSmelt(world, piece);
    }

    private static bool TryBeginSmelt(World world, Item piece)
    {
        uint smeltTool = ProfileManager.CurrentProfile.Trainer.SmeltTool;
        var tool = world.Items.Get(smeltTool);
        if (NearbyForge(world) == null || tool == null || !IsTongs(tool.Graphic) || (tool.Container != world.Player.Serial && tool.BackpackOrRootContainer != _bag))
            return false;
        if (piece.Hue != _metalHue)
        {
            // Beta can fall back to iron. Recycle the new piece, then rescan the crate.
            _betaStock = null;
        }
        _piece = piece.Serial;
        _recovery = Recovery.TargetPiece;
        _deadline = Time.Ticks + 5000;
        GameActions.DoubleClick(world, tool.Serial);
        return true;
    }

    private static bool HasAnotherOutput(World world)
    {
        foreach (var candidate in world.Items.Values)
            if (candidate.Serial != _piece && MatchesOutput(candidate))
                return true;
        return false;
    }

    internal static bool TryRecoveryCursor(World world, CursorTarget cursor, TargetType type)
    {
        if (_recovery is not (Recovery.TargetPiece or Recovery.TargetForge) || !Waiting(world) ||
            type != TargetType.Neutral || !TargetManager.IsLiveServerCursor(cursor, type))
            return false;
        var item = world.Items.Get(_piece);
        if (item == null || !MatchesOutput(item) || HasAnotherOutput(world))
        {
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            DropAttempt(world, "trainer_smith_ambiguous");
            return true;
        }
        if (_recovery == Recovery.TargetPiece)
        {
            _recovery = Recovery.TargetForge;
            _deadline = Time.Ticks + 5000;
            world.TargetManager.Target(_piece);
            return true;
        }
        var forge = NearbyForge(world);
        if (forge == null || (forge is Static && cursor != CursorTarget.Position))
        {
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            DropAttempt(world, "trainer_smith_recovery_retry");
            return true;
        }
        _recovery = Recovery.AwaitIngots;
        _deadline = Time.Ticks + 10000;
        if (forge is Item dynamicForge)
            world.TargetManager.Target(dynamicForge.Serial);
        else
            world.TargetManager.Target(forge.Graphic, forge.X, forge.Y, forge.Z);
        return true;
    }

    private static void DropAttempt(World world, string key)
    {
        // Release only a smithing gump tracked by this attempt so it cannot block the next one.
        if (_betaMaterialGump is { IsDisposed: false } materials)
            materials.Dispose();
        if (_betaGump is { IsDisposed: false } gump &&
            gump.FindControls<Button>().Any(button => button.ButtonID is 910008 or 5141 or 900010 or 900005))
            gump.Dispose();

        Reset();
        Warn(world, key);
    }

    internal static bool IsRecipeLabel(string recipe, string label) =>
        label.Equals(recipe, StringComparison.OrdinalIgnoreCase) || (recipe, label) switch
        {
            ("Breastplate", "platemail breastplate" or "platemail tunic") => true,
            ("Platemail Arms", "platemail sleeves") => true,
            ("Platemail Legs", "platemail leggings") => true,
            ("Platemail Gloves", "platemail gauntlets") => true,
            _ => false
        };

    private static bool Warn(World world, string key)
    {
        if (_warning != key)
            GameActions.Print(world, TazLang.Get(key), Constants.HUE_WARN);
        _warning = key;
        return false;
    }
}
