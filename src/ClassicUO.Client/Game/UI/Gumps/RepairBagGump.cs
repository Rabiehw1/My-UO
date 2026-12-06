#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Renderer;
using FontStashSharp.RichText;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class RepairBagGump : Gump
{
    private const int PanelWidth = 552;
    private const int PanelHeight = 540;
    private const int ContentWidth = PanelWidth - 32;
    private const int ToolY = 109;
    private const int BannerY = 156;
    private const int FooterY = 486;
    private static readonly Color Bronze = new(139, 103, 55);
    private static readonly Color Cream = new(242, 220, 183);
    private static readonly Color Amber = new(251, 204, 118);
    private static readonly Color Teal = new(35, 64, 63);
    private static readonly Color ToolGreen = new(43, 93, 54);
    private static readonly RepairBagRun.Method[] Methods =
    [
        RepairBagRun.Method.Blacksmithing, RepairBagRun.Method.Tailoring,
        RepairBagRun.Method.Carpentry, RepairBagRun.Method.MendingOil
    ];

    private sealed record ReviewItem(Item Item, string Name, DurabilityInfo Durability);

    private readonly Action<object> _pickBag;
    private readonly Queue<Item> _bags = new();
    private readonly HashSet<uint> _visited = new();
    private readonly List<uint> _itemSerials = new();
    private readonly Dictionary<RepairBagRun.Method, List<ReviewItem>> _groups = new();
    private readonly HashSet<RepairBagRun.Method> _collapsed = new();
    private readonly Dictionary<RepairBagRun.Method, string[]> _missing = new();
    private readonly DataBox _rows, _banner;
    private readonly ModernScrollArea _scroll;
    private readonly TextBox _status;
    private readonly PanelButton _select, _repairAll, _automatic, _close;
    private readonly Dictionary<RepairBagRun.Method, PanelButton> _toolButtons = new();
    private readonly bool _liveShard;
    private readonly List<RepairBagRun.Order> _orders = new();
    private readonly RepairBagRun _run;
    private Item? _root, _opening;
    private long _nextScan, _openDeadline, _nextReviewCheck;
    private int _unreadableBags;
    private bool _scanning, _waitingForProperties, _reviewing;

    internal static void Open(World world)
    {
        if (UIManager.GetGump<RepairBagGump>() is { } existing)
            existing.BringOnTop();
        else
            UIManager.Add(new RepairBagGump(world));
    }

    private RepairBagGump(World world) : base(world, 0, 0)
    {
        (X, Y, Width, Height) = (135, 110, PanelWidth, PanelHeight);
        CanMove = CanCloseWithRightClick = AcceptMouseInput = true;
        WantUpdateSize = false;

        Add(Fill(0, 0, Width, Height, Bronze));
        Add(Fill(2, 2, Width - 4, Height - 4, new Color(26, 22, 18)));
        Add(Fill(4, 4, Width - 8, 43, Teal));
        Add(Fill(4, 47, Width - 8, 1, Bronze));
        Add(Caption("Repair Bag", 48, 10, Width - 96, 25, center: true));
        AddIcon(this, 0x0FB0, 0, PanelWidth / 2 - 102, 9, 30);

        _liveShard = MageCraftMenu.IsOmegaLive(world.ServerName, ProfileManager.CurrentProfile?.ServerName,
            Settings.GlobalSettings.LastServerName, Settings.GlobalSettings.IP);
        _status = Add(Caption(_liveShard ? "Select a bag in your backpack." : "Repair Bag is available on Omega live.",
            16, 56, ContentWidth, 15, center: true, wrap: true));

        _banner = Add(new DataBox(16, BannerY, ContentWidth, 0));
        _scroll = Add(new ModernScrollArea(16, BannerY, ContentWidth, FooterY - BannerY)
        {
            TrackColor = new Color(45, 34, 25),
            ThumbColor = Bronze,
            ThumbHoverColor = Amber
        });
        _rows = _scroll.Add(new DataBox(0, 0, ContentWidth - 14, 0));

        _pickBag = PickBag;
        _run = new RepairBagRun(world);
        AddToolButton(RepairBagRun.Method.Blacksmithing, "Choose Hammer", 16);
        AddToolButton(RepairBagRun.Method.Tailoring, "Choose Sewing Kit", 192);
        AddToolButton(RepairBagRun.Method.Carpentry, "Choose Carpentry Tool", 368);
        _close = Add(new PanelButton(PanelWidth - 40, 10, 28, 27, "X", Dispose));
        Add(Fill(16, FooterY, ContentWidth, 1, Bronze));
        _select = Add(new PanelButton(16, FooterY + 10, 138, 32, "Select Bag", SelectBag) { IsEnabled = _liveShard });
        _select.SetTooltip("Target a bag inside your backpack. Repair Bag checks that bag and its sub-bags for damaged gear.");
        _automatic = Add(new PanelButton(200, FooterY + 10, 152, 32, "Auto Tools", () =>
        {
            _run.UseAutomaticTools();
            UpdateToolButtons();
            if (_root != null)
                ShowReview();
            else
                _status.Text = "Select a bag in your backpack.";
        }) { IsEnabled = _liveShard });
        _automatic.SetTooltip("Use automatic tool selection for all crafts.");
        _repairAll = Add(new PanelButton(PanelWidth - 154, FooterY + 10, 138, 32, "Repair All", StartRepair)
            { IsEnabled = false });
    }

    private void AddToolButton(RepairBagRun.Method method, string label, int x)
    {
        var button = Add(new PanelButton(x, ToolY, 168, 37, label, () => PickTool(method), fontSize: 14)
            { IsEnabled = _liveShard });
        button.SetTooltip($"Target the {RepairBagRun.ToolName(method)} you want to use.");
        _toolButtons.Add(method, button);
    }

    private void UpdateToolButtons()
    {
        foreach (var (method, button) in _toolButtons)
        {
            button.IsEnabled = _liveShard && !_scanning && !_run.Running;
            button.Background = _run.HasSelectedTool(method) ? ToolGreen : null;
        }
    }

    private void PickTool(RepairBagRun.Method method)
    {
        if (World.TargetManager.IsTargeting)
        {
            _status.Text = "Finish the current target first.";
            return;
        }

        string name = RepairBagRun.ToolName(method);
        _status.Text = $"Target the {name} to use.";
        World.TargetManager.SetTargeting(target =>
        {
            if (IsDisposed)
                return;
            if (target is not Item item || !_run.SelectTool(method, item))
            {
                _status.Text = $"Choose a {name} within reach.";
                return;
            }

            UpdateToolButtons();
            string message = $"Selected {name}.";
            if (_root != null)
                ShowReview(message);
            else
                _status.Text = message;
        });
    }

    public override void Dispose()
    {
        _run?.Stop();
        base.Dispose();
    }

    internal bool TryCursor(CursorTarget cursor, TargetType type, uint cursorId) => _run.TryCursor(cursor, type, cursorId);

    private void StartRepair()
    {
        if (!_run.Start(_root?.Serial ?? 0, _orders))
        {
            _status.Text = _run.Status;
            return;
        }

        _reviewing = false;
        _orders.Clear();
        _select.IsEnabled = _repairAll.IsEnabled = _automatic.IsEnabled = _close.IsEnabled = CanCloseWithRightClick = false;
        _status.Text = _run.Status;
        UpdateToolButtons();
        DrawReview();
    }

    private static AlphaBlendControl Fill(int x, int y, int width, int height, Color color) =>
        new(1f) { X = x, Y = y, Width = width, Height = height, BaseColor = color, WantUpdateSize = false };

    private static TextBox Caption(string text, int x, int y, int width, int size, bool center = false, Color? color = null, bool wrap = false)
    {
        var label = TextBox.GetOne(text, EmbeddedFontNames.ALAGARD, size, color ?? Cream,
            new TextBox.RTLOptions { Width = width, MultiLine = wrap, Align = center ? TextHorizontalAlignment.Center : TextHorizontalAlignment.Left });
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
        _itemSerials.Clear();
        _orders.Clear();
        _repairAll.IsEnabled = false;
        _reviewing = false;
        _groups.Clear();
        _missing.Clear();
        DrawReview();
        _unreadableBags = 0;
        _waitingForProperties = false;
        _nextScan = 0;
        _bags.Enqueue(bag);
        _scanning = true;
        UpdateToolButtons();
        _select.IsEnabled = false;
        _automatic.IsEnabled = false;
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
                _select.IsEnabled = _close.IsEnabled = CanCloseWithRightClick = true;
                ShowReview(_run.Status);
            }
            return;
        }

        long now = Environment.TickCount64;
        if (!_scanning)
        {
            if (_liveShard && now >= _nextReviewCheck)
            {
                _nextReviewCheck = now + 1000;
                UpdateToolButtons();
                if (_reviewing && RefreshMissing())
                {
                    UpdateOrders();
                    DrawReview();
                }
            }
            return;
        }

        if (now < _nextScan)
            return;

        if (_root is not { } root || World.Player?.Backpack is not { } backpack || !IsInside(root, backpack.Serial))
        {
            _scanning = false;
            UpdateToolButtons();
            _select.IsEnabled = true;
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
            if (bag != root && !IsInside(bag, root.Serial))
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
                else if (!item.ItemData.IsContainer && IsInside(item, root.Serial) &&
                    !RepairBagRun.IsJewelry(item.ItemData.Name, (Layer)item.ItemData.Layer))
                {
                    _itemSerials.Add(item.Serial);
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

    private void ShowReview(string? message = null)
    {
        _groups.Clear();
        foreach (uint serial in _itemSerials)
        {
            if (_root == null || World.Items.Get(serial) is not { } item || !IsInside(item, _root.Serial) ||
                RepairBagRun.IsJewelry(item.ItemData.Name, (Layer)item.ItemData.Layer))
                continue;

            World.OPL.TryGetNameAndData(item.Serial, out string name, out string data);
            DurabilityInfo durability = DurabilityManager.ParseDurability(item.Serial, item.Container, data ?? "");
            if (durability.Max <= 0 || durability.Current >= durability.Max)
                continue;

            string displayName = string.IsNullOrWhiteSpace(name) ? item.OPLName ?? item.Name ?? $"Item 0x{item.Serial:X}" : name;
            RepairBagRun.Method method = RepairBagRun.Classify(item.ItemData.Name, item.OriginalGraphic, displayName);
            if (!_groups.TryGetValue(method, out var group))
                _groups[method] = group = new List<ReviewItem>();

            group.Add(new ReviewItem(item, displayName, durability));
        }

        _scanning = false;
        _reviewing = true;
        UpdateToolButtons();
        _select.IsEnabled = _automatic.IsEnabled = true;
        RefreshMissing();
        UpdateOrders(message);
        DrawReview();
        _scroll.ResetScrollbarPosition();
    }

    private bool RefreshMissing()
    {
        bool changed = false;
        foreach (var method in Methods)
        {
            string[] missing = _groups.ContainsKey(method)
                ? _run.MissingSupplies(method).ToArray() : [];
            changed |= !_missing.TryGetValue(method, out var previous) || !missing.SequenceEqual(previous);
            _missing[method] = missing;
        }
        return changed;
    }

    private void UpdateOrders(string? message = null)
    {
        _orders.Clear();
        foreach (var (method, items) in _groups)
        {
            if (_missing[method].Length > 0)
                continue;

            foreach (var row in items)
            {
                Item item = row.Item;
                if (_root != null && IsInside(item, _root.Serial))
                    _orders.Add(new RepairBagRun.Order(item.Serial, item.Container, item.X, item.Y, method));
            }
        }

        _repairAll.IsEnabled = _orders.Count > 0;
        int damaged = _groups.Values.Sum(group => group.Count);
        _status.Text = message ?? $"{_orders.Count} ready · {damaged} damaged" +
            (_unreadableBags == 0 ? "" : $" · {_unreadableBags} bag(s) unreadable");
    }

    private void DrawReview()
    {
        _banner.Clear();
        _rows.Clear();
        int top = 0;
        if (_reviewing)
        {
            foreach (var method in Methods)
            {
                if (!_missing.TryGetValue(method, out var missing) || missing.Length == 0)
                    continue;

                var text = Caption($"Missing {string.Join(", ", missing)}", 12, top + 7,
                    ContentWidth - 24, 15, color: Amber, wrap: true);
                int height = Math.Max(34, text.Height + 13);
                _banner.Add(Fill(0, top, ContentWidth, height, new Color(145, 90, 29)));
                _banner.Add(Fill(1, top + 1, ContentWidth - 2, height - 2, new Color(82, 47, 17)));
                _banner.Add(text);
                top += height + 5;
            }
        }

        _banner.Height = top;
        _scroll.Y = BannerY + top;
        _scroll.UpdateHeight(FooterY - _scroll.Y - 7);
        int y = 0;
        foreach (var method in Methods)
        {
            _groups.TryGetValue(method, out var group);
            int count = group?.Count ?? 0;
            if (!_reviewing && count == 0)
                continue;

            bool expanded = count > 0 && !_collapsed.Contains(method);
            _rows.Add(new PanelButton(0, y, _rows.Width, 34,
                $"{(expanded ? "−" : "+")}    {GroupName(method)} ({count})", () =>
                {
                    if (count == 0)
                        return;
                    if (!_collapsed.Add(method))
                        _collapsed.Remove(method);
                    DrawReview();
                }, Teal, leftAligned: true));
            y += 36;
            if (!expanded || group == null)
                continue;

            foreach (ReviewItem row in group)
                y += AddItemRow(row, method, y);
            y += 6;
        }
        _rows.Height = y;
    }

    private int AddItemRow(ReviewItem row, RepairBagRun.Method method, int y)
    {
        var name = Caption(row.Name, 52, y + 9, 262, 16, wrap: true);
        int height = Math.Max(50, name.Height + 18);
        _rows.Add(Fill(0, y, _rows.Width, height, new Color(34, 28, 23)));
        _rows.Add(Fill(0, y + height - 1, _rows.Width, 1, new Color(76, 57, 36)));
        _rows.Add(Fill(8, y + (height - 34) / 2, 34, 34, new Color(53, 40, 27)));
        AddIcon(_rows, row.Item.DisplayedGraphic, row.Item.Hue, 10, y + (height - 30) / 2, 30);
        _rows.Add(name);
        _rows.Add(Caption($"{row.Durability.Current} / {row.Durability.Max}",
            320, y + (height - 18) / 2, 83, 16, center: true));
        bool ready = _missing[method].Length == 0;
        string? failure = _run.GetItemFailure(row.Item.Serial);
        Color badgeColor = ready && failure == null ? new Color(36, 66, 53) : new Color(67, 47, 27);
        _rows.Add(Fill(410, y + (height - 24) / 2, 88, 24, badgeColor));
        string label = !ready ? "Blocked" : failure == null ? "Ready" : "Retry";
        var status = Caption(label, 410, y + (height - 15) / 2, 88, 14, center: true, color: ready && failure == null ? Cream : Amber);
        if (failure != null)
        {
            status.AcceptMouseInput = true;
            status.SetTooltip(failure);
        }
        _rows.Add(status);
        return height;
    }

    private static void AddIcon(Control parent, ushort graphic, ushort hue, int x, int y, int size) =>
        parent.Add(new ItemIcon(graphic, hue, size) { X = x, Y = y });

    private sealed class ItemIcon : Control
    {
        private readonly SpriteInfo _art;
        private readonly Rectangle _source;
        private readonly Rectangle _destination;
        private readonly ushort _hue;
        private readonly bool _partialHue;

        internal ItemIcon(ushort graphic, ushort hue, int size)
        {
            Width = Height = size;
            AcceptMouseInput = WantUpdateSize = false;

            var arts = Client.Game.UO.Arts;
            _art = arts.GetArt(graphic);
            if (_art.Texture == null)
                return;

            // The cached bounds store the distance between the first and last visible pixel.
            Rectangle bounds = arts.GetRealArtBounds(graphic);
            var crop = new Rectangle(_art.UV.X + bounds.X, _art.UV.Y + bounds.Y, bounds.Width + 1, bounds.Height + 1);
            _source = bounds.IsEmpty ? _art.UV : Rectangle.Intersect(crop, _art.UV);
            if (_source.Width <= 0 || _source.Height <= 0)
                return;

            double scale = Math.Min(1d, (double)size / Math.Max(_source.Width, _source.Height));
            int width = Math.Max(1, (int)Math.Round(_source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(_source.Height * scale));
            _destination = new Rectangle((size - width) / 2, (size - height) / 2, width, height);
            _hue = hue;
            _partialHue = Client.Game.UO.FileManager.TileData.GetStaticTile(graphic).IsPartialHue;
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            if (_art.Texture == null || _destination.IsEmpty)
                return false;

            Rectangle destination = _destination;
            destination.Offset(x, y);
            batcher.Draw(_art.Texture, destination, _source, ShaderHueTranslator.GetHueVector(_hue, _partialHue, Alpha));
            return true;
        }
    }

    private static string GroupName(RepairBagRun.Method method) => method switch
    {
        RepairBagRun.Method.MendingOil => "Mending Oil",
        _ => method.ToString()
    };

    private sealed class PanelButton : Control
    {
        private readonly TextBox _label;
        private static readonly Color DefaultBackground = new(62, 44, 28);
        public Color? Background { get; set; }

        internal PanelButton(int x, int y, int width, int height, string text, Action click,
            Color? background = null, bool leftAligned = false, int? fontSize = null)
        {
            (X, Y, Width, Height) = (x, y, width, height);
            AcceptMouseInput = true;
            WantUpdateSize = false;
            Background = background;
            _label = Caption(text, leftAligned ? 12 : 4, 0, width - (leftAligned ? 16 : 8), fontSize ?? (height < 28 ? 13 : 16), center: !leftAligned, wrap: true);
            _label.Y = Math.Max(0, (height - _label.Height) / 2);
            Add(_label);
            MouseUp += (_, args) =>
            {
                if (IsEnabled && args.Button == MouseButtonType.Left && MouseIsOver)
                    click();
            };
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            Color background = Background ?? DefaultBackground;
            Color fill = IsEnabled ? (MouseIsOver ? Color.Lerp(background, Cream, 0.14f) : background) : new Color(44, 40, 36);
            Vector3 hue = ShaderHueTranslator.GetHueVector(0, false, Alpha);
            batcher.Draw(SolidColorTextureCache.GetTexture(fill), new Rectangle(x, y, Width, Height), hue);
            batcher.DrawRectangle(SolidColorTextureCache.GetTexture(IsEnabled ? Bronze : new Color(79, 70, 58)),
                x, y, Width, Height, hue);
            _label.Alpha = IsEnabled ? 1f : 0.52f;
            return base.Draw(batcher, x, y);
        }
    }
}
