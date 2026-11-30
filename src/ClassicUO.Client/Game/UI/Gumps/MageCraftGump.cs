#nullable enable
using System.Collections.Generic;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Controls;
using ClassicUO.Input;
using ClassicUO.Renderer;

namespace ClassicUO.Game.UI.Gumps;

internal sealed class MageCraftGump : NineSliceGump
{
    private readonly List<(MageCraftRecipe Recipe, StbTextBox Quantity)> _rows = new();
    private readonly Label _status;
    private readonly NiceButton _start, _stop;

    internal static void Open(World world)
    {
        if (UIManager.GetGump<MageCraftGump>() is { } existing)
            existing.BringOnTop();
        else
            UIManager.Add(new MageCraftGump(world));
    }

    private MageCraftGump(World world)
        : base(world, 120, 95, 445, 442, ModernUIConstants.ModernUIPanel, ModernUIConstants.ModernUIPanel_BorderSize, false)
    {
        CanMove = CanCloseWithRightClick = AcceptMouseInput = true;
        Add(new Label("Mage Craft", true, 0xFFFF, font: 1) { X = 18, Y = 14 });
        Add(new Label("Recipe", true, 0xFFFF) { X = 21, Y = 42 });
        Add(new Label("Skill", true, 0xFFFF) { X = 306, Y = 42 });
        Add(new Label("Quantity", true, 0xFFFF) { X = 358, Y = 42 });

        var scroll = new ScrollArea(15, 62, 412, 301, true) { AcceptMouseInput = true };
        var contents = new DataBox(0, 0, 1, 1) { WantUpdateSize = true };
        scroll.Add(contents);
        Add(scroll);

        int y = 1;
        MageCraftTool? group = null;
        foreach (var recipe in MageCraftRecipes.All)
        {
            if (group != recipe.Tool)
            {
                group = recipe.Tool;
                contents.Add(new Label(MageCraft.ToolName(recipe.Tool), true, 0x0481) { X = 6, Y = y });
                y += 24;
            }

            var label = new Label(recipe.Name, true, 0xFFFF) { X = 6, Y = y + 3, AcceptMouseInput = true };
            string materials = recipe.Tool == MageCraftTool.Mortar ? $"{recipe.Materials}, 1 empty bottle" : recipe.Materials;
            label.SetTooltip(materials);
            contents.Add(label);
            contents.Add(new Label(recipe.Skill.ToString(), true, 0xFFFF) { X = 290, Y = y + 3 });

            var quantity = new StbTextBox(1, max_char_count: 4, maxWidth: 48, isunicode: false, hue: 0x0386)
                { X = 345, Y = y, Width = 48, Height = 21, NumbersOnly = true };
            contents.Add(new AlphaBlendControl(0.65f) { X = 341, Y = y, Width = 54, Height = 21 });
            contents.Add(quantity);
            _rows.Add((recipe, quantity));
            y += 25;
        }

        _start = Action("Craft", 18, Start);
        _stop = Action("Stop", 110, world.MageCraft.Cancel);
        _status = new Label("", true, 0xFFFF, maxwidth: 404) { X = 18, Y = 404 };
        Add(_status);
    }

    private NiceButton Action(string title, int x, System.Action handler)
    {
        var button = new NiceButton(x, 373, 82, 25, ButtonAction.Activate, title)
            { IsSelectable = false, DisplayBorder = true };
        button.MouseUp += (_, args) =>
        {
            if (button.IsEnabled && args.Button == MouseButtonType.Left)
                handler();
        };
        Add(button);
        return button;
    }

    private void Start()
    {
        var orders = new List<(MageCraftRecipe, int)>();
        foreach (var (recipe, quantity) in _rows)
            if (int.TryParse(quantity.Text, out int count) && count > 0)
                orders.Add((recipe, count));
        World.MageCraft.Start(orders);
    }

    public override void Update()
    {
        base.Update();
        var craft = World.MageCraft;
        _start.IsEnabled = !craft.Running;
        _stop.IsEnabled = craft.Running;
        if (_status.Text != craft.Status)
            _status.Text = craft.Status;
    }
}
