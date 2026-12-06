#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using FontStashSharp.RichText;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class RepairBagGump : Gump
{
    private readonly Action<object> _pickBag;
    private readonly Queue<Item> _bags = new();
    private readonly HashSet<uint> _visited = new();
    private readonly List<Item> _items = new();
    private readonly DataBox _rows;
    private readonly TextBox _status;
    private readonly NiceButton _select, _repairAll;
    private readonly List<NiceButton> _toolButtons = new();
    private readonly TextBox _toolStatus;
    private readonly List<RepairBagRun.Order> _orders = new();
    private readonly RepairBagRun _run;
    private Item? _root, _opening;
    private long _nextScan, _openDeadline;
    private int _unreadableBags;
    private bool _scanning, _waitingForProperties;

    internal static void Open(World world)
    {
        if (UIManager.GetGump<RepairBagGump>() is { } existing)
            existing.BringOnTop();
        else
            UIManager.Add(new RepairBagGump(world));
    }

    private RepairBagGump(World world) : base(world, 0, 0)
    {
        (X, Y, Width, Height) = (135, 110, 500, 455);
        CanMove = CanCloseWithRightClick = AcceptMouseInput = true;
        WantUpdateSize = false;

        Add(Fill(0, 0, Width, Height, new Color(125, 93, 55)));
        Add(Fill(2, 2, Width - 4, Height - 4, new Color(24, 22, 20)));
        Add(Caption("Repair Bag", 0, 13, Width, 28, center: true));

        bool liveShard = MageCraftMenu.IsOmegaLive(world.ServerName, ProfileManager.CurrentProfile?.ServerName,
            Settings.GlobalSettings.LastServerName, Settings.GlobalSettings.IP);
        _status = Caption(liveShard
            ? "Select a bag in your backpack." : "Repair Bag is available on Omega live.",
            16, 55, 468, 16);
        _status.MultiLine = true;
        Add(_status);

        var scroll = new ModernScrollArea(16, 110, 468, 232);
        _rows = new DataBox(0, 0, 450, 1) { WantUpdateSize = true };
        scroll.Add(_rows);
        Add(scroll);

        _pickBag = PickBag;
        _run = new RepairBagRun(world);
        _select = AddButton(16, 406, "Select Bag", SelectBag);
        _select.SetTooltip("Scan a bag for damaged gear. Stand next to an anvil for blacksmith repairs.");
        _select.IsEnabled = liveShard;
        _repairAll = AddButton(352, 406, "Repair All", StartRepair);
        _repairAll.IsEnabled = false;
        _toolStatus = Caption("Repair tools · automatic", 16, 350, 330, 14);
        Add(_toolStatus);
        AddToolButton(16, "Hammer", RepairBagRun.Method.Blacksmithing, liveShard);
        AddToolButton(184, "Sewing Kit", RepairBagRun.Method.Tailoring, liveShard);
        AddToolButton(352, "Dovetail Saw", RepairBagRun.Method.Carpentry, liveShard);
        NiceButton automatic = AddButton(184, 406, "Auto Tools", () =>
        {
            _run.UseAutomaticTools();
            _toolStatus.Text = "Repair tools · automatic";
            if (_root != null)
                ShowReview();
        });
        automatic.IsEnabled = liveShard;
        _toolButtons.Add(automatic);
    }

    private NiceButton AddButton(int x, int y, string label, Action action)
    {
        var button = new NiceButton(x, y, 132, 30, ButtonAction.Activate, label)
        {
            IsSelectable = false,
            AlwaysShowBackground = true,
            DisplayBorder = true
        };
        button.MouseUp += (_, args) =>
        {
            if (button.IsEnabled && args.Button == MouseButtonType.Left)
                action();
        };
        Add(button);
        return button;
    }

    private void AddToolButton(int x, string label, RepairBagRun.Method method, bool liveShard)
    {
        NiceButton button = AddButton(x, 371, label, () => PickTool(method));
        button.IsEnabled = liveShard;
        button.SetTooltip("Choose a specific tool from your backpack.");
        _toolButtons.Add(button);
    }

    private void PickTool(RepairBagRun.Method method)
    {
        if (World.TargetManager.IsTargeting)
        {
            _toolStatus.Text = "Finish the current target first.";
            return;
        }

        string name = RepairBagRun.ToolName(method);
        _toolStatus.Text = $"Target the {name} to use.";
        World.TargetManager.SetTargeting(target =>
        {
            if (IsDisposed)
                return;
            if (target is not Item item || !_run.SelectTool(method, item))
            {
                _toolStatus.Text = $"Choose a {name} from your backpack.";
                return;
            }

            _toolStatus.Text = $"Selected {name} · 0x{item.Serial:X}";
            if (_root != null)
                ShowReview();
        });
    }

    internal bool TryCursor(CursorTarget cursor, TargetType type) => _run.TryCursor(cursor, type);

    private void StartRepair()
    {
        if (!_run.Start(_root?.Serial ?? 0, _orders))
        {
            _status.Text = _run.Status;
            return;
        }

        _orders.Clear();
        _select.IsEnabled = _repairAll.IsEnabled = CanCloseWithRightClick = false;
        _status.Text = _run.Status;
        SetToolButtons(false);
    }

    private static AlphaBlendControl Fill(int x, int y, int width, int height, Color color) =>
        new(1f) { X = x, Y = y, Width = width, Height = height, BaseColor = color, WantUpdateSize = false };

    private static TextBox Caption(string text, int x, int y, int width, int size, bool center = false)
    {
        var label = TextBox.GetOne(text, EmbeddedFontNames.ALAGARD, size, new Color(242, 220, 183),
            new TextBox.RTLOptions { Width = width, Align = center ? TextHorizontalAlignment.Center : TextHorizontalAlignment.Left });
        label.X = x;
        label.Y = y;
        label.AcceptMouseInput = false;
        return label;
    }

    private void SelectBag()
    {
        if (World.TargetManager.IsTargeting)
        {
            _status.Text = "Finish the current target first.";
            return;
        }

        _status.Text = "Target the bag to inspect.";
        World.TargetManager.SetTargeting(_pickBag);
    }

    private void PickBag(object target)
    {
        if (IsDisposed)
            return;

        Item? backpack = World.Player?.Backpack;
        if (target is not Item bag || backpack == null || bag == backpack ||
            !IsBag(bag) || !IsInside(bag, backpack.Serial))
        {
            _status.Text = "Target a bag inside your backpack.";
            return;
        }

        _root = bag;
        _opening = null;
        _bags.Clear();
        _visited.Clear();
        _items.Clear();
        _orders.Clear();
        _repairAll.IsEnabled = false;
        _rows.Clear();
        _unreadableBags = 0;
        _waitingForProperties = false;
        _nextScan = 0;
        _bags.Enqueue(bag);
        _bags.Enqueue(backpack);
        _scanning = true;
        _select.IsEnabled = false;
        SetToolButtons(false);
        _status.Text = "Reading the bag and its sub-bags…";
    }

    private static bool IsBag(Item item) =>
        !item.IsCorpse && (item.OriginalGraphic is 0x0E75 or 0x0E76 or 0x0E79 or 0x09B0 ||
            item.ItemData.IsContainer && (item.ItemData.Name?.Contains("bag", StringComparison.OrdinalIgnoreCase) == true ||
                                          item.ItemData.Name?.Contains("pouch", StringComparison.OrdinalIgnoreCase) == true));

    private bool IsInside(Item item, uint container) => RepairBagRun.IsInside(World, item, container);

    public override void Update()
    {
        base.Update();
        if (_run.Running)
        {
            _run.Update();
            _status.Text = _run.Status;
            if (!_run.Running)
            {
                _select.IsEnabled = CanCloseWithRightClick = true;
                SetToolButtons(true);
            }
            return;
        }

        long now = Environment.TickCount64;
        if (!_scanning || now < _nextScan)
            return;

        if (_root is not { } root || World.Player?.Backpack is not { } backpack || !IsInside(root, backpack.Serial))
        {
            _scanning = false;
            _select.IsEnabled = true;
            SetToolButtons(true);
            _status.Text = "The selected bag is no longer in your backpack.";
            return;
        }

        if (_opening is { } opened)
        {
            if (!opened.Opened && now < _openDeadline)
                return;

            _opening = null;
            if (opened.Opened)
            {
                _bags.Enqueue(opened);
                _nextScan = now + 250;
            }
            else
                _unreadableBags++;
            return;
        }

        if (_bags.TryDequeue(out Item? bag))
        {
            if (bag != backpack && !IsInside(bag, backpack.Serial))
            {
                _unreadableBags++;
                return;
            }

            if (_visited.Contains(bag.Serial))
                return;

            if (!bag.Opened)
            {
                _opening = bag;
                _openDeadline = now + 2500;
                _nextScan = now + 250;
                GameActions.DoubleClick(World, bag.Serial, ignoreQueue: true);
                return;
            }

            if (!_visited.Add(bag.Serial))
                return;

            foreach (Item item in World.Items.Values.Where(item => !item.IsDestroyed && item.Container == bag.Serial))
            {
                if (IsBag(item))
                    _bags.Enqueue(item);
                else if (!item.ItemData.IsContainer && IsInside(item, root.Serial))
                {
                    _items.Add(item);
                    World.OPL.Contains(item.Serial);
                }
            }
            return;
        }

        if (!_waitingForProperties)
        {
            _waitingForProperties = true;
            _nextScan = now + 2000;
            return;
        }

        ShowReview();
    }

    private void SetToolButtons(bool enabled)
    {
        foreach (NiceButton button in _toolButtons)
            button.IsEnabled = enabled;
    }

    private void ShowReview()
    {
        _rows.Clear();
        _orders.Clear();
        SetToolButtons(true);
        _scanning = false;
        _select.IsEnabled = true;
        int y = 0;
        int damaged = 0;
        foreach (Item item in _items)
        {
            if (_root == null || !IsInside(item, _root.Serial))
                continue;

            World.OPL.TryGetNameAndData(item.Serial, out string name, out string data);
            DurabilityInfo durability = DurabilityManager.ParseDurability(item.Serial, item.Container, data ?? "");
            if (durability.Max > 0 && durability.Current >= durability.Max)
                continue;

            if (durability.Max == 0 && !item.ItemData.IsWearable && !item.ItemData.IsWeapon)
                continue;

            RepairBagRun.Method method = RepairBagRun.Classify(item.ItemData.Name);
            string detail;
            if (durability.Max == 0)
                detail = "Skipped · durability unavailable";
            else if (method == RepairBagRun.Method.Unknown)
                detail = $"{durability.Current} / {durability.Max} · unsupported repair method";
            else
            {
                string? missing = _run.FindMissingSupply(method);
                detail = $"{durability.Current} / {durability.Max} · {method}";
                if (missing == null)
                    _orders.Add(new RepairBagRun.Order(item.Serial, item.Container, item.X, item.Y, method));
                else
                    detail += $" · missing {missing}";
            }
            if (durability.Max > 0)
                damaged++;

            _rows.Add(Caption(string.IsNullOrWhiteSpace(name) ? item.Name ?? $"Item 0x{item.Serial:X}" : name, 4, y, 442, 16));
            _rows.Add(Caption(detail, 4, y + 20, 442, 14));
            y += 43;
        }

        _repairAll.IsEnabled = _orders.Count > 0;
        _status.Text = $"{_orders.Count} ready of {damaged} damaged item(s)." +
            (_unreadableBags == 0 ? "" : $" {_unreadableBags} bag(s) could not be opened.");
    }
}
