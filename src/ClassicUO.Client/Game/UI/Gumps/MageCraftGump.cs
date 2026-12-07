#nullable enable
using System;
using System.Collections.Generic;
using ClassicUO.Assets;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Renderer;
using FontStashSharp.RichText;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class MageCraftGump : Gump
{
    private const int PanelWidth = 510;
    private const int PanelHeight = 513;
    private const int RowHeight = 38;
    private static readonly Color Bronze = new(125, 93, 55);
    private static readonly Color Gold = new(190, 145, 85);
    private static readonly Color Cream = new(242, 220, 183);
    private static readonly Color Divider = new(78, 62, 44);
    private readonly List<(MageCraftRecipe Recipe, StbTextBox Quantity)> _rows = new();
    private readonly TextBox _status;
    private readonly Checkbox _closeToOmegaCrate;
    private readonly CraftButton _start, _stop;

    internal static void Open(World world)
    {
        if (UIManager.GetGump<MageCraftGump>() is { } existing)
            existing.BringOnTop();
        else
            UIManager.Add(new MageCraftGump(world));
    }

    private MageCraftGump(World world) : base(world, 0, 0)
    {
        X = 120;
        Y = 95;
        Width = PanelWidth;
        Height = PanelHeight;
        CanMove = CanCloseWithRightClick = AcceptMouseInput = true;
        WantUpdateSize = false;

        Add(Fill(0, 0, PanelWidth, PanelHeight, new Color(13, 12, 11)));
        Add(Fill(4, 4, PanelWidth - 8, PanelHeight - 8, new Color(24, 22, 20)));
        Add(new Trim(0, 0, PanelWidth, PanelHeight, Bronze));
        Add(new Trim(3, 3, PanelWidth - 6, PanelHeight - 6, Gold));
        foreach (int cornerX in new[] { 7, PanelWidth - 11 })
            foreach (int cornerY in new[] { 7, PanelHeight - 11 })
                Add(Fill(cornerX, cornerY, 4, 4, Gold));

        Add(Caption("Mage Craft", 129, 11, 251, 31, center: true));
        Add(Fill(22, 28, 107, 1, Bronze));
        Add(Fill(381, 28, 107, 1, Bronze));
        var craft = world.MageCraft;
        bool liveShard = craft.IsLiveShard;
        Add(Fill(17, 52, 476, 1, Divider));
        Add(Caption("Recipe", 22, 61, 270, 17));
        Add(Caption("Skill", 345, 61, 42, 17, center: true));
        Add(Caption("Quantity", 418, 61, 63, 17, center: true));

        Add(Fill(17, 85, 476, 328, new Color(15, 14, 13)));
        Add(new Trim(17, 85, 476, 328, Bronze));
        var scroll = new ModernScrollArea(19, 87, 472, 324)
        {
            TrackColor = new Color(35, 29, 23),
            ThumbColor = Bronze,
            ThumbHoverColor = Gold,
            ThumbPressedColor = Cream,
            ButtonColor = new Color(54, 43, 30),
            ButtonHoverColor = Bronze,
            ButtonPressedColor = Gold,
            ArrowColor = Cream
        };

        var contents = new DataBox(0, 0, 460, 1) { WantUpdateSize = true };
        scroll.Add(contents);
        Add(scroll);

        int y = 0;
        MageCraftTool? group = null;
        foreach (var recipe in MageCraftRecipes.All)
        {
            if (group != recipe.Tool)
            {
                group = recipe.Tool;
                contents.Add(Fill(0, y, 458, 25, new Color(57, 47, 35)));
                contents.Add(Caption(MageCraft.ToolName(recipe.Tool), 12, y + 2, 374, 18));
                y += 25;
            }

            contents.Add(Fill(0, y, 458, RowHeight, new Color(23, 21, 19)));
            contents.Add(Fill(0, y + RowHeight - 1, 458, 1, new Color(45, 39, 32)));
            AddRecipeIcon(contents, recipe, y);
            var label = Caption(recipe.Name, 49, y + 9, 270, 17);
            label.AcceptMouseInput = true;
            string materials = recipe.Tool == MageCraftTool.Mortar ? $"{recipe.Materials}, 1 empty bottle" : recipe.Materials;
            string starter = MageCraftRecipes.StarterFor(recipe, liveShard);
            label.SetTooltip($"/c[#66F2FF]Start with: {starter}\n/c[#FFFFFF]{materials}");
            contents.Add(label);
            contents.Add(Caption(recipe.Skill.ToString(), 326, y + 9, 42, 17, center: true));

            contents.Add(Fill(403, y + 7, 54, 24, new Color(11, 10, 9)));
            contents.Add(new Trim(403, y + 7, 54, 24, Bronze));
            var quantity = new StbTextBox(1, max_char_count: 4, maxWidth: 46, isunicode: false, hue: 0x0386)
                { X = 407, Y = y + 9, Width = 46, Height = 19, NumbersOnly = true };
            contents.Add(quantity);
            _rows.Add((recipe, quantity));
            y += RowHeight;
        }

        Add(Fill(17, 423, 476, 1, Divider));
        _closeToOmegaCrate = new Checkbox(0x00D2, 0x00D3, "Close to Omega Crate", 1, 0x0386) { X = 20, Y = 432 };
        _closeToOmegaCrate.SetTooltip("When you are near an Omega Crate, the shard can pull potion ingredients from it. Keep the starting ingredient in your backpack so Mage Craft can target it. For Rebirth, Mage Craft will brew a missing Elixir first.");
        Add(_closeToOmegaCrate);
        Add(_start = new CraftButton(310, 459, 88, 34, "Craft", Start, primary: true));
        Add(_stop = new CraftButton(404, 459, 88, 34, "Stop", craft.Cancel));
        _stop.IsEnabled = false;
        _status = Caption("", 20, 456, 280, 15);
        _status.MultiLine = true;
        Add(_status);
    }

    private static AlphaBlendControl Fill(int x, int y, int width, int height, Color color) =>
        new(1f) { X = x, Y = y, Width = width, Height = height, BaseColor = color, WantUpdateSize = false };

    private static TextBox Caption(string text, int x, int y, int width, int size, bool center = false)
    {
        var caption = TextBox.GetOne(text, EmbeddedFontNames.ALAGARD, size, Cream,
            new TextBox.RTLOptions { Width = width, Align = center ? TextHorizontalAlignment.Center : TextHorizontalAlignment.Left });
        caption.X = x;
        caption.Y = y;
        caption.AcceptMouseInput = false;
        return caption;
    }

    private static void AddRecipeIcon(DataBox contents, MageCraftRecipe recipe, int y)
    {
        // These are display icons. The crafting queue identifies output separately.
        (ushort Graphic, ushort Hue) art = recipe.Tool switch
        {
            MageCraftTool.Spellbook => (0x1F4C, 0),
            MageCraftTool.Mortar => (recipe.StarterGraphic switch
            {
                0x0F85 => (ushort)0x0F0C, // Heal
                0x0F88 => (ushort)0x0F0A, // Poison
                0x0F8C => (ushort)0x0F0D, // Explosion
                0x0F7B => (ushort)0x0F08, // Agility
                0x0F7A => (ushort)0x0F0B, // Refresh
                0x0F86 => (ushort)0x0F09, // Strength
                0x0F8D => (ushort)0x0F06, // Night Sight
                0x0F84 => (ushort)0x0F07, // Cure
                _ => (ushort)0x0EFC
            }, 0),
            _ => recipe.Name switch
            {
                "Tamla Heal" => (0x0F0C, 0x009B),
                "Grand Mage Refresh Elixir" => (0x0EFC, 0x0486),
                "Dispel" => (0x0F04, 0x0502),
                "Totem" => (0x2009, 0x02EA),
                "Rebirth" => (0x0E28, 0x0995),
                "Taint's Minor Transmutation" or "Taint's Major Transmutation" => (0x0E2B, 0x0000),
                "Invisibility" => (0x0E29, 0x0000),
                "Phandel's Fine Intellect" or "Phandel's Fabulous Intellect" or "Phandel's Fantastic Intellect" => (0x0E2A, 0x0000),
                _ => (0x0EFC, 0)
            }
        };

        ushort fallbackGraphic = recipe.Name == "Totem" ? (ushort)0x1AE1 : (ushort)0;
        contents.Add(new RecipeIcon(y, art.Graphic, art.Hue, fallbackGraphic));
    }

    private sealed class RecipeIcon : Control
    {
        private readonly SpriteInfo _art;
        private readonly Rectangle _source;
        private readonly Rectangle _destination;
        private readonly bool _partialHue;
        private readonly ushort _hue;

        public RecipeIcon(int rowY, ushort graphic, ushort hue, ushort fallbackGraphic)
        {
            (X, Y, Width, Height) = (6, rowY, 35, RowHeight);
            AcceptMouseInput = WantUpdateSize = false;

            var arts = Client.Game.UO.Arts;
            _hue = hue;
            _art = arts.GetArt(graphic);
            Rectangle bounds = arts.GetRealArtBounds(graphic);
            if (fallbackGraphic != 0 && (_art.Texture == null || bounds.Width <= 0 || bounds.Height <= 0))
            {
                graphic = fallbackGraphic;
                _art = arts.GetArt(graphic);
                bounds = arts.GetRealArtBounds(graphic);
            }

            if (_art.Texture == null || bounds.Width <= 0 || bounds.Height <= 0)
                return;

            // The art cache reports the distance between the first and last visible pixels.
            int visibleWidth = bounds.Width + 1;
            int visibleHeight = bounds.Height + 1;
            _source = new Rectangle(_art.UV.X + bounds.X, _art.UV.Y + bounds.Y, visibleWidth, visibleHeight);
            double scale = Math.Min(1.0, 32.0 / Math.Max(visibleWidth, visibleHeight));
            int width = Math.Max(1, (int)Math.Round(visibleWidth * scale));
            int height = Math.Max(1, (int)Math.Round(visibleHeight * scale));
            _destination = new Rectangle((Width - width) / 2, (Height - height) / 2, width, height);
            _partialHue = Client.Game.UO.FileManager.TileData.GetStaticTile(graphic).IsPartialHue;
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            if (_art.Texture == null || _source.IsEmpty)
                return false;

            Rectangle destination = _destination;
            destination.Offset(x, y);
            batcher.Draw(_art.Texture, destination, _source, ShaderHueTranslator.GetHueVector(_hue, _partialHue, Alpha));
            return true;
        }
    }

    private sealed class Trim : Control
    {
        private readonly Color _color;

        internal Trim(int x, int y, int width, int height, Color color)
        {
            (X, Y, Width, Height, _color) = (x, y, width, height, color);
            AcceptMouseInput = WantUpdateSize = false;
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            batcher.DrawRectangle(SolidColorTextureCache.GetTexture(_color), x, y, Width - 1, Height - 1,
                ShaderHueTranslator.GetHueVector(0, false, Alpha));
            return true;
        }
    }

    private sealed class CraftButton : Control
    {
        private readonly bool _primary;
        private readonly TextBox _label;
        private readonly Action _click;

        internal CraftButton(int x, int y, int width, int height, string title, Action click, bool primary = false)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
            WantUpdateSize = false;
            _primary = primary;
            _click = click;
            Add(_label = Caption(title, 0, height >= 34 ? 5 : 3, Width, height >= 34 ? 21 : 16, center: true));
        }

        public override void OnMouseUp(int x, int y, MouseButtonType button)
        {
            if (IsEnabled && button == MouseButtonType.Left && x >= 0 && y >= 0 && x < Width && y < Height)
                _click();
        }

        public override bool Draw(UltimaBatcher2D batcher, int x, int y)
        {
            Color background = !IsEnabled ? new Color(38, 36, 33)
                : MouseIsOver ? new Color(100, 73, 43)
                : _primary ? new Color(68, 49, 31) : new Color(53, 43, 32);
            Color border = !IsEnabled ? new Color(81, 72, 61) : Gold;
            Vector3 hue = ShaderHueTranslator.GetHueVector(0, false, Alpha);
            batcher.Draw(SolidColorTextureCache.GetTexture(background), new Rectangle(x, y, Width, Height), hue);
            batcher.DrawRectangle(SolidColorTextureCache.GetTexture(border), x, y, Width - 1, Height - 1, hue);
            batcher.DrawRectangle(SolidColorTextureCache.GetTexture(Divider), x + 2, y + 2, Width - 5, Height - 5, hue);
            _label.Alpha = IsEnabled ? 1f : 0.48f;
            return base.Draw(batcher, x, y);
        }
    }

    private void Start()
    {
        var orders = new List<(MageCraftRecipe, int)>();
        foreach (var (recipe, quantity) in _rows)
            if (int.TryParse(quantity.Text, out int count) && count > 0)
                orders.Add((recipe, count));
        if (World.MageCraft.Start(orders, _closeToOmegaCrate.IsChecked))
            foreach (var (_, quantity) in _rows)
                quantity.SetText(string.Empty);
    }

    public override void Update()
    {
        base.Update();
        var craft = World.MageCraft;
        _start.IsEnabled = !craft.Running;
        _stop.IsEnabled = craft.Running && !craft.RunningForTraining;
        if (_status.Text != craft.Status)
            _status.Text = craft.Status;
    }
}
