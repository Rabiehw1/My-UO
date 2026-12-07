using System.Collections.Generic;
using ClassicUO.Game;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.UI.Gumps;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class InfoBarConsumablesTests
{
    [Theory]
    [InlineData("<BASEFONT COLOR=#ffcc00>50 Serpent's Scales</BASEFONT>", null, "Serpent's Scales")]
    [InlineData("14 <basefont color=yellow>Bandages</basefont>", 14, "Bandages")]
    [InlineData("Ginseng\nSpell reagent", null, "Ginseng")]
    [InlineData("7th Anniversary Token", null, "7th Anniversary Token")]
    public void CounterCaptionsRemoveTooltipMarkupAndStackAmounts(string label, int? amount, string expected)
    {
        Assert.Equal(expected, InfoBarConsumableCatalog.CleanLabel(label, amount));
    }

    [Fact]
    public void CountsNestedBackpackStacksByOriginalGraphicAndHue()
    {
        Client.UnitTestingActive = true;
        var world = new World();
        var backpack = new Item(world);
        var pouch = new Item(world);
        backpack.PushToBack(pouch);

        backpack.PushToBack(new Item(world) { Graphic = 0x0E21, Amount = 12 });
        pouch.PushToBack(new Item(world) { Graphic = 0x0E21, Amount = 30 });
        pouch.PushToBack(new Item(world) { Graphic = 0x0E21, OriginalHue = 42, Amount = 9 });
        pouch.PushToBack(new Item(world) { Graphic = 0x0F3F, Amount = 186 });
        pouch.PushToBack(new Item(world) { Graphic = 0x0F85, Amount = 18 });

        var counts = new Dictionary<(ushort Graphic, ushort Hue), long>
        {
            [(0x0E21, 0)] = 0,
            [(0x0E21, 42)] = 0,
            [(0x0F3F, 0)] = 0,
            [(0x0F88, 0)] = 0
        };
        StackedInfoBarPanel.CountContents(backpack, counts);

        Assert.Equal(42, counts[((ushort)0x0E21, 0)]);
        Assert.Equal(9, counts[((ushort)0x0E21, 42)]);
        Assert.Equal(186, counts[((ushort)0x0F3F, 0)]);
        Assert.Equal(0, counts[((ushort)0x0F88, 0)]);
        Assert.Equal(4, counts.Count);
    }
}
