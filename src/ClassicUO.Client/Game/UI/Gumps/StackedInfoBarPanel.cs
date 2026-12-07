#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Renderer;
using ClassicUO.Utility;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class StackedInfoBarPanel : Control
{
    private const int DefaultWidth = 740;
    private const int FullHeight = 58;
    private const int CompactHeight = 50;
    private const int FullVitalWidth = 155;
    private const int CompactVitalWidth = 110;
    private const int TileWidth = 82;
    private const int TileHeight = 46;
    private const int TileGap = 4;
    private const int ToolbarWidth = 52;
    private const int Padding = 6;
    private const int GripSize = 14;
    private static readonly Color Tile = new(17, 15, 13);
    private static readonly Color Bronze = new(151, 113, 65);
    private static readonly Color Divider = new(79, 59, 38);
    private static readonly Color Cream = new(242, 224, 194);
    private static readonly Color HealthRed = new(211, 61, 61);
    private static readonly Color PoisonGreen = new(88, 196, 91);
    private static readonly Color ManaBlue = new(61, 142, 239);
    private static readonly Color StaminaAmber = new(229, 165, 55);

    private readonly InfoBarGump _owner;
    private World World => _owner.World;
    private readonly Profile _profile;
    private readonly Action<object> _counterTarget;
    private readonly Vital _health, _mana, _stamina;
    private readonly Vital[] _vitals;
    private readonly StripButton _add, _previous, _next;
    private readonly ResizeGrip _resize;
    private readonly List<CounterTile> _tiles = new();
    private readonly Dictionary<(ushort Graphic, ushort Hue), long> _counts = new();
    private readonly Dictionary<string, long> _ammoCounts = new();
    private readonly bool _compact;
    private int _firstCounter, _visibleCount;
    private uint _nextCountAt;

    private int VitalWidth => _compact ? CompactVitalWidth : FullVitalWidth;
    private int CounterStart => _vitals.Length == 0 ? Padding : Padding * 3 + VitalWidth;
    private int MinimumWidth => CounterStart + TileWidth + ToolbarWidth;
    private int MinimumHeight => _compact ? CompactHeight : FullHeight;

    internal StackedInfoBarPanel(InfoBarGump owner, Profile profile)
    {
        _owner = owner;
        _profile = profile;
        _profile.InfoBarConsumables ??= [];
        _counterTarget = AddTargetedCounter;
        _compact = profile.InfoBarCompactVitals;
        WantUpdateSize = false;
        CanMove = true;
        AcceptMouseInput = true;
        CanCloseWithRightClick = false;
        SetTooltip(TazLang.Get("infobar_move"));

        _health = Add(new Vital(TazLang.Get("infobar_health"), HealthRed, VitalWidth, _compact));
        _mana = Add(new Vital(TazLang.Get("mana"), ManaBlue, VitalWidth, _compact));
        _stamina = Add(new Vital(TazLang.Get("stamina"), StaminaAmber, VitalWidth, _compact));
        _health.IsVisible = profile.InfoBarShowHealth;
        _mana.IsVisible = profile.InfoBarShowMana;
        _stamina.IsVisible = profile.InfoBarShowStamina;
        _vitals = new[] { _health, _mana, _stamina }.Where(vital => vital.IsVisible).ToArray();
        _add = Add(new StripButton("+", 20, 19, TazLang.Get("infobar_add_counter"), BeginTarget));
        _previous = Add(new StripButton("<", 17, 16, TazLang.Get("infobar_previous_counters"), () => ScrollCounters(-1)));
        _next = Add(new StripButton(">", 17, 16, TazLang.Get("infobar_next_counters"), () => ScrollCounters(1)));
        _resize = Add(new ResizeGrip(this));
        ReloadCounters();
    }

    internal Point FitSize(Point requested, Point bounds)
    {
        int width = requested.X > 0 ? requested.X :
            Math.Max(DefaultWidth, CounterStart + _tiles.Count * (TileWidth + TileGap) - TileGap + ToolbarWidth);
        int height = requested.Y > 0 ? requested.Y - FullHeight + MinimumHeight : MinimumHeight;
        return new Point(
            Math.Clamp(width, MinimumWidth, Math.Max(MinimumWidth, bounds.X)),
            Math.Clamp(height, MinimumHeight, Math.Max(MinimumHeight, bounds.Y)));
    }

    internal Point ToStoredSize(Point size) =>
        new(Math.Max(MinimumWidth, size.X), Math.Max(MinimumHeight, size.Y) + FullHeight - MinimumHeight);

    internal void Arrange(int width, int height)
    {
        (Width, Height) = (width, height);
        for (int i = 0; i < _vitals.Length; i++)
        {
            int rowHeight = (Height - Padding * 2) / _vitals.Length;
            _vitals[i].Location = new Point(Padding, Padding + i * rowHeight + (rowHeight - Vital.RowHeight) / 2);
        }
        int toolsX = Width - ToolbarWidth + 2;
        _add.Location = new Point(toolsX, Padding);
        _previous.Location = new Point(toolsX, Height - Padding - _previous.Height);
        _next.Location = new Point(toolsX + _previous.Width + 2, _previous.Y);
        _resize.Location = new Point(Width - GripSize, Height - GripSize);
        _visibleCount = Math.Max(0, (Width - CounterStart - ToolbarWidth + TileGap) / (TileWidth + TileGap));
        ArrangeCounters();
        UpdateLock();
    }

    internal void UpdateLock() => _resize.IsVisible = !_owner.IsLocked;

    private void ArrangeCounters()
    {
        int lastStart = Math.Max(0, _tiles.Count - _visibleCount);
        _firstCounter = Math.Clamp(_firstCounter, 0, lastStart);
        _previous.IsVisible = _next.IsVisible = lastStart > 0;
        _previous.IsEnabled = _firstCounter > 0;
        _next.IsEnabled = _firstCounter < lastStart;
        for (int i = 0; i < _tiles.Count; i++)
        {
            CounterTile tile = _tiles[i];
            tile.IsVisible = i >= _firstCounter && i < _firstCounter + _visibleCount;
            if (tile.IsVisible)
                tile.Location = new Point(CounterStart + (i - _firstCounter) * (TileWidth + TileGap), (Height - TileHeight) / 2);
        }
    }

    private void ScrollCounters(int direction)
    {
        _firstCounter += direction;
        ArrangeCounters();
    }

    public override void OnMouseWheel(MouseEventType delta)
    {
        if (delta is MouseEventType.WheelScrollUp or MouseEventType.WheelScrollDown)
            ScrollCounters(delta == MouseEventType.WheelScrollUp ? -1 : 1);
    }

    public override void Update()
    {
        if (World.Player is { } player)
        {
            _health.Refresh(player.Hits, player.HitsMax, player.IsPoisoned);
            _mana.Refresh(player.Mana, player.ManaMax);
            _stamina.Refresh(player.Stamina, player.StaminaMax);

            uint now = Time.Ticks;
            if (_tiles.Count > 0 && (int)(now - _nextCountAt) >= 0)
            {
                _nextCountAt = now + 250;
                RefreshCounts(player.Backpack);
            }
        }

        base.Update();
    }

    public override void Dispose()
    {
        base.Dispose();

        if (World.TargetManager.IsCurrentTargetingAction(_counterTarget))
            World.TargetManager.CancelTarget(preserveAutoTarget: true);
    }

    public override bool Draw(UltimaBatcher2D batcher, int x, int y)
    {
        DrawRect(batcher, x, y, Width, Height, Color.Black, 0.64f);
        batcher.DrawRectangle(SolidColorTextureCache.GetTexture(Bronze), x, y, Width - 1, Height - 1,
            ShaderHueTranslator.GetHueVector(0));
        if (_vitals.Length > 0)
            DrawRect(batcher, x + CounterStart - Padding, y + Padding, 1, Height - Padding * 2, Divider);
        return base.Draw(batcher, x, y);
    }

    private void BeginTarget()
    {
        if (World.TargetManager.IsTargeting || TargetManager.NextAutoTarget.IsSet)
        {
            GameActions.Print(World, TazLang.Get("infobar_counter_busy"), Constants.HUE_WARN);
            return;
        }

        if (World.Player?.Backpack == null)
        {
            GameActions.Print(World, TazLang.Get("infobar_counter_invalid"), Constants.HUE_WARN);
            return;
        }

        GameActions.Print(World, TazLang.Get("infobar_target_counter"));
        World.TargetManager.SetTargeting(_counterTarget);
    }

    private void AddTargetedCounter(object? target)
    {
        if (target == null || IsDisposed || !ReferenceEquals(_profile, ProfileManager.CurrentProfile))
            return;

        if (target is not Item { IsDestroyed: false } item || World.Player?.Backpack is not { } backpack ||
            item.BackpackOrRootContainer != backpack.Serial || item.OriginalGraphic == 0)
        {
            GameActions.Print(World, TazLang.Get("infobar_counter_invalid"), Constants.HUE_WARN);
            return;
        }

        var itemType = GetItemType(item);
        string? ammoKey = InfoBarConsumableCatalog.AmmoKey(
            string.IsNullOrWhiteSpace(item.OPLName) ? item.Name : item.OPLName, itemType.Graphic, itemType.Hue);
        if (_profile.InfoBarConsumables.Exists(counter => counter != null && (ammoKey != null
            ? InfoBarConsumableCatalog.AmmoKey(counter) == ammoKey
            : InfoBarConsumableCatalog.AmmoKey(counter) == null && (counter.Graphic, counter.Hue) == itemType)))
        {
            GameActions.Print(World, TazLang.Get("infobar_counter_duplicate"), Constants.HUE_WARN);
            return;
        }

        string label = InfoBarConsumableCatalog.CleanLabel(item.GetNormalizedName(showAmount: false), item.Amount);
        _profile.InfoBarConsumables.Add(new InfoBarConsumable(itemType.Graphic, itemType.Hue, label) { AmmoName = ammoKey });
        _owner.RefreshStackedCounters();
        _firstCounter = Math.Max(0, _tiles.Count - _visibleCount);
        ArrangeCounters();
        _profile.Save();
    }

    private void RemoveCounter(InfoBarConsumable counter)
    {
        if (IsDisposed || !ReferenceEquals(_profile, ProfileManager.CurrentProfile) || !_profile.InfoBarConsumables.Remove(counter))
            return;

        _owner.RefreshStackedCounters();
        _profile.Save();
    }

    internal void ReloadCounters()
    {
        foreach (CounterTile tile in _tiles)
            tile.Dispose();
        _tiles.Clear();

        foreach (InfoBarConsumable counter in _profile.InfoBarConsumables)
        {
            if (counter is not { Graphic: > 0 })
                continue;

            _tiles.Add(Add(new CounterTile(_owner, counter, () => RemoveCounter(counter))));
        }

        RefreshCounts(World.Player?.Backpack);
    }

    private void RefreshCounts(Item? backpack)
    {
        _counts.Clear();
        _ammoCounts.Clear();
        foreach (CounterTile tile in _tiles)
        {
            if (tile.AmmoKey is { } key)
                _ammoCounts[key] = 0;
            else
                _counts[tile.ItemType] = 0;
        }

        if ((_counts.Count > 0 || _ammoCounts.Count > 0) && backpack != null)
            CountContents(backpack, _counts, _ammoCounts.Count > 0 ? _ammoCounts : null);

        if (_counts.ContainsKey((InfoBarConsumableCatalog.Gold, 0)))
            _counts[(InfoBarConsumableCatalog.Gold, 0)] = World.Player?.Gold ?? 0;

        foreach (CounterTile tile in _tiles)
            tile.Refresh(tile.AmmoKey is { } key ? _ammoCounts[key] : _counts[tile.ItemType]);
    }

    internal static void CountContents(Item container, Dictionary<(ushort Graphic, ushort Hue), long> counts,
        Dictionary<string, long>? ammunition = null)
    {
        for (LinkedObject child = container.Items; child != null; child = child.Next)
        {
            if (child is not Item { IsDestroyed: false } item)
                continue;

            var itemType = GetItemType(item);
            int amount = Math.Max(1, (int)item.Amount);
            if (counts.TryGetValue(itemType, out long count))
                counts[itemType] = count + amount;

            if (ammunition != null)
            {
                string name = string.IsNullOrWhiteSpace(item.OPLName) ? item.Name : item.OPLName;
                if (InfoBarConsumableCatalog.AmmoKey(name, itemType.Graphic, itemType.Hue) is { } key
                    && ammunition.TryGetValue(key, out long ammoCount))
                    ammunition[key] = ammoCount + amount;
            }

            if (item.Items != null)
                CountContents(item, counts, ammunition);
        }
    }

    private static (ushort Graphic, ushort Hue) GetItemType(Item item) =>
        (item.OriginalGraphic, (ushort)((item.ReceivedHue ?? item.OriginalHue ?? item.Hue) & 0x3FFF));

    private static TextBox Caption(string text, int x, int y, int width, int size, TextBox.RTLOptions options, Color? color = null)
    {
        options.Width = width;
        options.ConvertHtmlColors = false;
        options.SupportsCommands = false;
        var caption = TextBox.GetOne(text, EmbeddedFontNames.ALAGARD, size, color ?? Cream, options);
        caption.X = x;
        caption.Y = y;
        caption.AcceptMouseInput = false;
        return caption;
    }

    private static string FitCaption(string text, int width, int size)
    {
        text = StringHelper.RemoveUnpairedSurrogates(text);
        var font = TrueTypeLoader.Instance.GetFont(EmbeddedFontNames.ALAGARD, size);
        if (font == null || font.MeasureString(text).X <= width)
            return text;

        int[] starts = StringInfo.ParseCombiningCharacters(text);
        int min = 0, max = starts.Length - 1;
        while (min < max)
        {
            int middle = (min + max + 1) / 2;
            if (font.MeasureString(text[..starts[middle]] + "…").X <= width)
                min = middle;
            else
                max = middle - 1;
        }

        return text[..starts[min]] + "…";
    }

    private static void DrawRect(UltimaBatcher2D batcher, int x, int y, int width, int height, Color color, float alpha = 1f) =>
        batcher.Draw(SolidColorTextureCache.GetTexture(color), new Rectangle(x, y, width, height), ShaderHueTranslator.GetHueVector(0, false, alpha));

    private static void DrawFrame(UltimaBatcher2D batcher, int x, int y, int width, int height, Color fill, Color border)
    {
        DrawRect(batcher, x, y, width, height, fill);
        batcher.DrawRectangle(SolidColorTextureCache.GetTexture(border), x, y, width - 1, height - 1, ShaderHueTranslator.GetHueVector(0));
    }

    private sealed class Vital : Control
    {
        internal const int RowHeight = 15;
        private readonly Color _color;
        private readonly string _label;
        private readonly TextBox? _value;
        private readonly Rectangle _meter;
        private int _current = -1, _maximum = -1;
        private bool _poisoned;

        internal Vital(string label, Color color, int width, bool compact)
        {
            (Width, Height) = (width, RowHeight);
            CanMove = true;
            CanCloseWithRightClick = false;
            WantUpdateSize = false;
            _color = color;
            _label = label;
            SetTooltip(label);
            _meter = compact ? new Rectangle(0, 4, Width, 8) : new Rectangle(50, 4, Width - 110, 8);
            if (!compact)
            {
                Add(Caption(FitCaption(label, 49, 12), 0, 0, 49, 12, TextBox.RTLOptions.Default()));
                _value = Add(Caption("", Width - 56, 0, 56, 12, TextBox.RTLOptions.DefaultRightAligned()));
            }
        }

        internal void Refresh(int current, int maximum, bool poisoned = false)
        {
            if (_poisoned != poisoned)
            {
                _poisoned = poisoned;
                SetTooltip(poisoned ? TazLang.Get("infobar_poisoned") : _label);
            }

            if (_current == current && _maximum == maximum)
                return;

            (_current, _maximum) = (current, maximum);
            if (_value != null)
                _value.Text = $"{current}/{maximum}";
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            int meterX = x + _meter.X;
            int meterY = y + _meter.Y;
            DrawFrame(batcher, meterX, meterY, _meter.Width, _meter.Height, Color.Black, Bronze);
            int innerWidth = _meter.Width - 2;
            int filled = _maximum > 0 ? (int)Math.Round(innerWidth * Math.Clamp(_current / (double)_maximum, 0, 1)) : 0;
            if (filled > 0)
            {
                Color color = _poisoned ? PoisonGreen : _color;
                DrawRect(batcher, meterX + 1, meterY + 1, filled, _meter.Height - 2, color);
                DrawRect(batcher, meterX + 1, meterY + 1, filled, 1, Color.Lerp(color, Color.White, 0.28f));
            }

            return base.Draw(batcher, x, y);
        }
    }

    private sealed class CounterTile : Control
    {
        internal (ushort Graphic, ushort Hue) ItemType { get; }
        internal string? AmmoKey { get; }
        private readonly TextBox _quantity;
        private long _lastCount = -1;

        internal CounterTile(InfoBarGump owner, InfoBarConsumable counter, Action remove)
        {
            Width = TileWidth;
            Height = TileHeight;
            CanCloseWithRightClick = false;
            AcceptMouseInput = true;
            CanMove = true;
            WantUpdateSize = false;
            ItemType = (counter.Graphic, counter.Hue);
            AmmoKey = InfoBarConsumableCatalog.AmmoKey(counter);
            string label = InfoBarConsumableCatalog.CounterLabel(counter);

            const int iconSize = 18;
            Add(new ItemArtIcon(counter.Graphic, counter.Hue, iconSize) { X = (Width - iconSize) / 2, Y = 2 });
            Add(Caption(FitCaption(label, Width - 6, 11), 3, 19, Width - 6, 11, TextBox.RTLOptions.DefaultCentered()));
            _quantity = Add(Caption("", 3, 31, Width - 6, 12, TextBox.RTLOptions.DefaultCentered()));

            SetTooltip(label);
            ContextMenu = new ContextMenuControl(owner);
            ContextMenu.Add(TazLang.Get("infobar_remove_counter"), remove);
        }

        internal void Refresh(long count)
        {
            if (_lastCount == count)
                return;

            _lastCount = count;
            _quantity.Text = count.ToString();
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            if (IsDisposed)
                return false;

            DrawFrame(batcher, x, y, Width, Height, MouseIsOver ? Color.Lerp(Tile, Cream, 0.08f) : Tile, Bronze);
            if (batcher.ClipBegin(x + 2, y + 2, Width - 4, Height - 4))
            {
                base.Draw(batcher, x, y);
                batcher.ClipEnd();
            }

            return true;
        }
    }

    private sealed class StripButton : Control
    {
        internal StripButton(string label, int width, int height, string tooltip, Action click)
        {
            (Width, Height) = (width, height);
            AcceptMouseInput = true;
            CanCloseWithRightClick = false;
            WantUpdateSize = false;
            Add(Caption(label, 0, 0, Width, 13, TextBox.RTLOptions.DefaultCentered()));
            SetTooltip(tooltip);
            MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtonType.Left && MouseIsOver && UIManager.LastControlMouseDown(MouseButtonType.Left) == this)
                    click();
            };
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            DrawFrame(batcher, x, y, Width, Height, MouseIsOver ? Color.Lerp(Tile, Cream, 0.16f) : Tile, Bronze);
            return base.Draw(batcher, x, y);
        }
    }

    private sealed class ResizeGrip : Control
    {
        private readonly StackedInfoBarPanel _panel;
        private Point _startMouse, _startSize;
        private bool _dragging;

        internal ResizeGrip(StackedInfoBarPanel panel)
        {
            _panel = panel;
            Width = Height = GripSize;
            AcceptMouseInput = true;
            CanCloseWithRightClick = false;
            WantUpdateSize = false;
            SetTooltip(TazLang.Get("infobar_resize"));
        }

        public override void OnMouseDown(int x, int y, MouseButtonType button)
        {
            if (button != MouseButtonType.Left || _panel._owner.IsLocked)
                return;

            _startMouse = Mouse.Position;
            _startSize = new Point(_panel.Width, _panel.Height);
            _dragging = true;
        }

        public override void OnMouseUp(int x, int y, MouseButtonType button)
        {
            if (button == MouseButtonType.Left && _dragging)
                Finish();
        }

        public override void Update()
        {
            base.Update();
            if (!_dragging)
                return;

            if (Mouse.LButtonPressed)
                Resize();
            else
                Finish();
        }

        private void Resize()
        {
            // The grip sits at the lower right. The top and left edges stay anchored.
            Point size = _startSize + Mouse.Position - _startMouse;
            _panel._owner.ResizeStackedTo(size);
        }

        private void Finish()
        {
            Resize();
            _dragging = false;
            if (_startSize != new Point(_panel.Width, _panel.Height))
                _panel._owner.SaveStackedSize();
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            for (int i = 0; i < 3; i++)
                DrawRect(batcher, x + Width - 3 - i * 3, y + Height - 3 - i * 3, 2, 2, MouseIsOver ? Cream : Bronze);
            return true;
        }
    }
}
