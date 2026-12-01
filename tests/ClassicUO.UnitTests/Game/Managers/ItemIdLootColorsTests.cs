using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using Microsoft.Xna.Framework;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class ItemIdLootColorsTests
{
    [Theory]
    [InlineData("Substantial Dragon Slayer Mystical War Fork of Devastation", "gold")]
    [InlineData("Grandmaster Macefighter's Substantial Quarterstaff of Devastation", "cyan")]
    [InlineData("Peerless Mystical Viking Sword of Devastation", "cyan")]
    [InlineData("Grandmaster Dragon Slayer War Fork of Devastation", "gold")]
    [InlineData("Adept Dragon Slayer War Fork of Devastation", "white")]
    [InlineData("Apprentice Dragon Slayer War Fork of Devastation", "white")]
    [InlineData("Broadsword of Vanquishing", "white")]
    [InlineData("War Mace of Devastation", "white")]
    [InlineData("Dragon Slayer Mystical Bardiche", "white")]
    [InlineData("Warlord's Cloak", "gold")]
    [InlineData("King’s Shield", "gold")]
    [InlineData("Magister's Hat", "gold")]
    [InlineData("Oracle’s Necklace", "gold")]
    [InlineData("Acrobat’s Gloves", "gold")]
    [InlineData("Escape Artist's Boots", "gold")]
    [InlineData("Hero's Necklace", "white")]
    public void ColorsIdentifiedItems(string item, string expected)
    {
        var colors = new ItemIdLootColors();
        var result = colors.Observe($"It appears to be a {item},", TextType.SYSTEM, true, 0);
        Assert.Equal(expected switch
        {
            "gold" => ItemIdLootColors.Gold,
            "cyan" => ItemIdLootColors.Cyan,
            _ => Color.White
        }, result!.Color);
    }

    [Theory]
    [InlineData(8, 60, true)]
    [InlineData(10, 60, true)]
    [InlineData(9, 22, false)]
    [InlineData(7, 110, false)]
    [InlineData(10, 50, false)]
    public void UpdatesTheItemAfterItsSpellDetailsArrive(int circle, int chance, bool purple)
    {
        var colors = new ItemIdLootColors();
        var result = colors.Observe("It appears to be a Massive Crescent Blade of Celestial Fury,", TextType.SYSTEM, true, 0);
        Assert.Equal(Color.White, result!.Color);
        Assert.Null(colors.Observe($"Circle: {circle}", TextType.SYSTEM, true, 1));
        Assert.Null(colors.Observe($"Chance: {chance}%", TextType.SYSTEM, true, 2));
        Assert.Equal(purple ? ItemIdLootColors.Purple : Color.White, result.Color);
    }

    [Fact]
    public void DiscardsPendingDetailsOnTheNextItemOrWhenDisabled()
    {
        var colors = new ItemIdLootColors();
        const string resultLine = "It appears to be a Massive Axe of Necro Fury,";
        Assert.Null(colors.Observe(resultLine, TextType.SYSTEM, false, 0));

        var first = colors.Observe(resultLine, TextType.SYSTEM, true, 0);
        colors.Observe("Circle: 9", TextType.SYSTEM, true, 1);
        var second = colors.Observe(resultLine, TextType.SYSTEM, true, 2);
        colors.Observe("Chance: 80", TextType.SYSTEM, true, 3);
        Assert.Equal(Color.White, first!.Color);
        Assert.Equal(Color.White, second!.Color);

        colors.Observe("Circle: 9", TextType.SYSTEM, false, 4);
        colors.Observe("Circle: 9", TextType.SYSTEM, true, 5);
        Assert.Equal(Color.White, second.Color);
    }
}
