#nullable enable

using System;
using System.Collections.Generic;
using ClassicUO.Assets;
using ClassicUO.Configuration;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Renderer;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class StackedInfoBarPanel : Control
{
    internal const int PanelWidth = 416;
    internal const int PanelHeight = 133;
    private const int VitalWidth = 198;
    private const int TileWidth = 70;
    private const int TileHeight = 55;
    private const int TileGap = 5;
    private static readonly Color Panel = new(22, 19, 16);
    private static readonly Color Tile = new(29, 24, 19);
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
    private readonly ModernScrollArea _counterArea;
    private readonly List<CounterTile> _tiles = new();
    private readonly Dictionary<(ushort Graphic, ushort Hue), long> _counts = new();
    private uint _nextCountAt;

    internal StackedInfoBarPanel(InfoBarGump owner, Profile profile)
    {
        _owner = owner;
        _profile = profile;
        _profile.InfoBarConsumables ??= [];
        _counterTarget = AddTargetedCounter;
        (Width, Height) = (PanelWidth, PanelHeight);
        WantUpdateSize = false;

        _health = Add(new Vital(TazLang.Get("infobar_health"), HealthRed, 12));
        _mana = Add(new Vital(TazLang.Get("mana"), ManaBlue, 52));
        _stamina = Add(new Vital(TazLang.Get("stamina"), StaminaAmber, 92));

        _counterArea = Add(new ModernScrollArea(225, 9, TileWidth * 2 + TileGap + 12, TileHeight * 2 + TileGap)
        {
            CanMove = false,
            TrackColor = Tile,
            ThumbColor = Bronze,
            ThumbHoverColor = Cream,
            ArrowColor = Cream
        });
        var add = Add(new AddCounterButton(BeginTarget) { X = 386, Y = 9 });
        add.SetTooltip(TazLang.Get("infobar_add_counter"));
        RebuildCounters();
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
        DrawFrame(batcher, x, y, Width, Height, Panel, Bronze);
        DrawRect(batcher, x + 217, y + 8, 1, Height - 16, Divider);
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
        if (_profile.InfoBarConsumables.Exists(counter => (counter.Graphic, counter.Hue) == itemType))
        {
            GameActions.Print(World, TazLang.Get("infobar_counter_duplicate"), Constants.HUE_WARN);
            return;
        }

        _profile.InfoBarConsumables.Add(new InfoBarConsumable(itemType.Graphic, itemType.Hue, item.GetNormalizedName(showAmount: false)));
        RebuildCounters();
        _counterArea.ScrollToEnd();
        _profile.Save();
    }

    private void RemoveCounter(InfoBarConsumable counter)
    {
        if (IsDisposed || !ReferenceEquals(_profile, ProfileManager.CurrentProfile) || !_profile.InfoBarConsumables.Remove(counter))
            return;

        RebuildCounters();
        _profile.Save();
    }

    private void RebuildCounters()
    {
        _counterArea.Clear();
        _tiles.Clear();
        int index = 0;
        foreach (InfoBarConsumable counter in _profile.InfoBarConsumables)
        {
            if (counter is not { Graphic: > 0 })
                continue;

            int x = index % 2 * (TileWidth + TileGap);
            int y = index / 2 * (TileHeight + TileGap);
            var tile = _counterArea.Add(new CounterTile(_owner, counter, () => RemoveCounter(counter)) { X = x, Y = y });
            _tiles.Add(tile);
            index++;
        }

        if (_tiles.Count == 0)
            _counterArea.Add(Caption(TazLang.Get("infobar_counter_empty"), 0, 44, TileWidth * 2 + TileGap, 13,
                TextBox.RTLOptions.DefaultCentered()));

        RefreshCounts(World.Player?.Backpack);
    }

    private void RefreshCounts(Item? backpack)
    {
        _counts.Clear();
        foreach (CounterTile tile in _tiles)
            _counts[tile.ItemType] = 0;

        if (_counts.Count > 0 && backpack != null)
            CountContents(backpack, _counts);

        foreach (CounterTile tile in _tiles)
            tile.Refresh(_counts[tile.ItemType]);
    }

    internal static void CountContents(Item container, Dictionary<(ushort Graphic, ushort Hue), long> counts)
    {
        for (LinkedObject child = container.Items; child != null; child = child.Next)
        {
            if (child is not Item { IsDestroyed: false } item)
                continue;

            var itemType = GetItemType(item);
            if (counts.TryGetValue(itemType, out long count))
                counts[itemType] = count + Math.Max(1, (int)item.Amount);

            if (item.Items != null)
                CountContents(item, counts);
        }
    }

    private static (ushort Graphic, ushort Hue) GetItemType(Item item) =>
        (item.OriginalGraphic, (ushort)((item.ReceivedHue ?? item.OriginalHue ?? item.Hue) & 0x3FFF));

    private static string GetCounterLabel(InfoBarConsumable counter)
    {
        if (!string.IsNullOrWhiteSpace(counter.Label))
            return counter.Label;

        return counter.Graphic switch
        {
            0x0E21 => TazLang.Get("healingassistant_bandages"),
            0x0F3F => TazLang.Get("infobar_arrows"),
            0x0F85 => TazLang.Get("ginseng"),
            0x0F88 => TazLang.Get("nightshade"),
            _ => TazLang.Get("infobar_counter_unnamed", [counter.Graphic.ToString("X4")])
        };
    }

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

    private static void DrawRect(UltimaBatcher2D batcher, int x, int y, int width, int height, Color color) =>
        batcher.Draw(SolidColorTextureCache.GetTexture(color), new Rectangle(x, y, width, height), ShaderHueTranslator.GetHueVector(0));

    private static void DrawFrame(UltimaBatcher2D batcher, int x, int y, int width, int height, Color fill, Color border)
    {
        DrawRect(batcher, x, y, width, height, fill);
        batcher.DrawRectangle(SolidColorTextureCache.GetTexture(border), x, y, width - 1, height - 1, ShaderHueTranslator.GetHueVector(0));
    }

    private sealed class Vital : Control
    {
        private readonly Color _color;
        private readonly TextBox _value, _poisonLabel;
        private int _current = -1, _maximum = -1;

        internal Vital(string label, Color color, int y)
        {
            (X, Y, Width, Height) = (11, y, VitalWidth, 31);
            WantUpdateSize = false;
            _color = color;
            Add(Caption(label, 0, 0, 68, 16, TextBox.RTLOptions.Default()));
            _value = Add(Caption("", 120, 0, Width - 120, 16, TextBox.RTLOptions.DefaultRightAligned()));
            _poisonLabel = Add(Caption(TazLang.Get("infobar_poisoned"), 67, 2, 56, 12, TextBox.RTLOptions.Default(), PoisonGreen));
            _poisonLabel.IsVisible = false;
        }

        internal void Refresh(int current, int maximum, bool poisoned = false)
        {
            _poisonLabel.IsVisible = poisoned;
            if (_current == current && _maximum == maximum)
                return;

            (_current, _maximum) = (current, maximum);
            _value.Text = $"{current} / {maximum}";
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            const int barY = 19;
            const int barHeight = 11;
            DrawFrame(batcher, x, y + barY, Width, barHeight, Color.Black, Bronze);

            int innerWidth = Width - 3;
            int filled = _maximum > 0 ? (int)Math.Round(innerWidth * Math.Clamp(_current / (double)_maximum, 0, 1)) : 0;
            if (filled > 0)
            {
                Color color = _poisonLabel.IsVisible ? PoisonGreen : _color;
                DrawRect(batcher, x + 1, y + barY + 1, filled, barHeight - 3, color);
                DrawRect(batcher, x + 1, y + barY + 1, filled, 1, Color.Lerp(color, Color.White, 0.28f));
            }

            return base.Draw(batcher, x, y);
        }
    }

    private sealed class CounterTile : Control
    {
        internal (ushort Graphic, ushort Hue) ItemType { get; }
        private readonly TextBox _quantity;
        private long _lastCount = -1;

        internal CounterTile(InfoBarGump owner, InfoBarConsumable counter, Action remove)
        {
            Width = TileWidth;
            Height = TileHeight;
            CanCloseWithRightClick = false;
            AcceptMouseInput = true;
            WantUpdateSize = false;
            ItemType = (counter.Graphic, counter.Hue);
            string label = GetCounterLabel(counter);

            const int iconSize = 24;
            Add(new ItemArtIcon(counter.Graphic, counter.Hue, iconSize) { X = (Width - iconSize) / 2, Y = 3 });
            Add(Caption(label, 3, 26, Width - 6, 12, TextBox.RTLOptions.DefaultCentered()));
            _quantity = Add(Caption("", 3, 39, Width - 6, 14, TextBox.RTLOptions.DefaultCentered()));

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

    private sealed class AddCounterButton : Control
    {
        internal AddCounterButton(Action click)
        {
            Width = Height = 22;
            AcceptMouseInput = true;
            WantUpdateSize = false;
            MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtonType.Left && MouseIsOver && UIManager.LastControlMouseDown(MouseButtonType.Left) == this)
                    click();
            };
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            DrawFrame(batcher, x, y, Width, Height, MouseIsOver ? Color.Lerp(Tile, Cream, 0.16f) : Tile, Bronze);
            DrawRect(batcher, x + 6, y + 10, 10, 2, Cream);
            DrawRect(batcher, x + 10, y + 6, 2, 10, Cream);
            return true;
        }
    }
}
