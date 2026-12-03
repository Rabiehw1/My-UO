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

    [Theory]
    [InlineData("Dreams Tainted Fury")]
    [InlineData("Nagash’s Staff of Sorcery")]
    [InlineData("Plate Helm of Drakon")]
    [InlineData("Halberd of Alchetraz")]
    [InlineData("The Heartwood")]
    public void NamedGmItemsUseOrangeInChatAndGrid(string name)
    {
        var colors = new ItemIdLootColors();
        var result = colors.Observe($"It appears to be {name},", TextType.SYSTEM, true, 0);

        Assert.Equal(ItemIdLootColors.Orange, result!.Color);
        Assert.Equal(ItemIdLootColors.Orange, colors.GetGridColor(name, null));
        Assert.Null(colors.GetGridColor("Ordinary Axe of Terror", null));
    }

    [Theory]
    [InlineData(0x27A8, 0x050C, true)]
    [InlineData(0x27A8, 0x0000, false)]
    [InlineData(0x27A9, 0x050C, false)]
    public void HeartwoodAppearanceRequiresBothGraphicAndHue(ushort graphic, ushort hue, bool expected)
    {
        Assert.Equal(expected ? ItemIdLootColors.Orange : (Color?)null,
            ItemIdLootColors.GetKnownAppearanceColor(graphic, hue));
    }

    [Theory]
    [InlineData(0x3D3D)]
    [InlineData(0x3D3E)]
    public void ChristmasPresentsUseGoldByNameAndAppearance(ushort graphic)
    {
        var colors = new ItemIdLootColors();
        var result = colors.Observe("It appears to be a Christmas Present.", TextType.SYSTEM, true, 0);

        Assert.Equal(ItemIdLootColors.Gold, result!.Color);
        Assert.Equal(ItemIdLootColors.Gold, colors.GetGridColor("Christmas Present", null));
        Assert.Equal(ItemIdLootColors.Gold, ItemIdLootColors.GetKnownAppearanceColor(graphic, 0));
        Assert.Null(ItemIdLootColors.GetKnownAppearanceColor(graphic, 1));
    }

    [Fact]
    public void GmWeaponStaysOrangeWhenItsSpellQualifiesForPurple()
    {
        var colors = new ItemIdLootColors();
        const string name = "The Heartwood";
        var result = colors.Observe($"It appears to be {name},", TextType.SYSTEM, true, 0);
        colors.Observe("Circle: 10", TextType.SYSTEM, true, 1);
        colors.Observe("Chance: 90%", TextType.SYSTEM, true, 2);

        Assert.Equal(ItemIdLootColors.Orange, result!.Color);
        Assert.Equal(ItemIdLootColors.Orange, colors.GetGridColor(name, "Circle: 10\nChance: 90%"));
    }

    [Fact]
    public void GridUsesTheSameRulesAndUpdatesWhenItemIdDetailsArrive()
    {
        var colors = new ItemIdLootColors();
        const string name = "Massive Crescent Blade of Celestial Fury";

        Assert.Null(colors.GetGridColor(name, null));
        Assert.Equal(ItemIdLootColors.Gold, colors.GetGridColor("a King’s Shield", null));
        Assert.Equal(ItemIdLootColors.Cyan, colors.GetGridColor("a Peerless Viking Sword of Devastation", null));
        var result = colors.Observe($"It appears to be {name},", TextType.SYSTEM, true, 0);
        Assert.Equal(Color.White, colors.GetGridColor(name, null));
        colors.Observe("Circle: 8", TextType.SYSTEM, true, 1);
        colors.Observe("Chance: 60", TextType.SYSTEM, true, 2);
        Assert.Equal(result!.Color, colors.GetGridColor($"/c[yellow]a {name}", null));
        Assert.Equal(Color.White, colors.GetGridColor(name, "Circle: 9\nChance: 22"));
    }

    [Fact]
    public void GridDoesNotGuessBetweenConflictingSameNameResults()
    {
        var colors = new ItemIdLootColors();
        const string name = "Massive Axe of Necro Fury";
        colors.Observe($"It appears to be a {name},", TextType.SYSTEM, true, 0);
        colors.Observe("Circle: 8", TextType.SYSTEM, true, 1);
        colors.Observe("Chance: 90", TextType.SYSTEM, true, 2);
        colors.Observe($"It appears to be a {name},", TextType.SYSTEM, true, 3);
        colors.Observe("Circle: 8", TextType.SYSTEM, true, 4);
        colors.Observe("Chance: 20", TextType.SYSTEM, true, 5);

        Assert.Null(colors.GetGridColor(name, null));
        Assert.Equal(ItemIdLootColors.Purple, colors.GetGridColor(name, "Circle: 8\nChance: 90%"));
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
