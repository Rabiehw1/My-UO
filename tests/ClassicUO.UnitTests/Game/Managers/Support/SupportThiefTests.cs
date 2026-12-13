using ClassicUO.Game.Managers.Support;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Support;

public class SupportThiefTests
{
    [Theory]
    [InlineData("You have unlocked a level 2 chest!", 2)]
    [InlineData("You see: You have unlocked a level 6\nchest!", 6)]
    [InlineData("YOU HAVE UNLOCKED A LEVEL 12 CHEST!", 12)]
    [InlineData("The lock quickly yields to your skill.", null)]
    [InlineData("You have 5 minutes to loot the chest.", null)]
    public void ReadsTheLevelFromTheShardUnlockConfirmation(string message, int? expected)
    {
        Assert.Equal(expected, SupportChestPicker.ParseChestLevel(message));
    }

    [Theory]
    [InlineData(10f, 10)]
    [InlineData(15f, 10)]
    [InlineData(15.1f, 9)]
    [InlineData(50f, 6)]
    [InlineData(100f, 3)]
    [InlineData(120f, 2)]
    [InlineData(150f, 1)]
    public void HidingRangeFollowsTheShardTable(float skill, int range)
    {
        Assert.Equal(range, SupportHiding.BlockingRange(skill));
    }

    [Fact]
    public void ThiefDrinksHealPotionsAndHides()
    {
        var abilities = SupportClassPresets.Create(SupportClass.Thief);

        Assert.Contains(abilities, a => a.Role == SupportRole.LowHealth && a.Action == SupportActionType.UseItem);
        Assert.Contains(abilities, a => a.Role == SupportRole.Hide && a.Action == SupportActionType.Hide);
        Assert.All(abilities, a => Assert.True(SupportClassPresets.CanUseRole(SupportClass.Thief, a.Role)));
    }

    [Fact]
    public void ThiefOnlyLooksAfterItself()
    {
        Assert.False(SupportClassPresets.CanUseRole(SupportClass.Thief, SupportRole.Heal));
        Assert.False(SupportClassPresets.CanUseRole(SupportClass.Thief, SupportRole.Cure));
        Assert.True(SupportClassPresets.CanAttack(SupportClass.Thief));
    }

    [Fact]
    public void ThiefThrowsShurikensEvery45SecondsAtLevelSixRange()
    {
        SupportAbility shuriken = SupportClassPresets.Create(SupportClass.Thief).Find(a => a.Role == SupportRole.AreaAttack)!;

        Assert.Equal(SupportActionType.UseItem, shuriken.Action);
        Assert.Equal(0x27AC, shuriken.ItemGraphic);
        Assert.Equal(45_000, shuriken.CooldownMs);
        Assert.Equal(18, shuriken.Range);
    }
}
