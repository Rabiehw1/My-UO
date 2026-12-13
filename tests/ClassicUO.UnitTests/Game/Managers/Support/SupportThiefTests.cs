using ClassicUO.Game;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers;
using ClassicUO.Game.Managers.Support;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Support;

public class SupportThiefTests
{
    [Fact]
    public void SavedLeaderOnlyBlocksSoloActionsWhileFollowing()
    {
        var settings = new SupportAgentSave { Class = SupportClass.Thief, LeaderSerial = 123 };
        Assert.True(settings.FollowingLeader);
        settings.ActiveFollow.Enabled = false;
        Assert.False(settings.FollowingLeader);
    }

    [Theory]
    [InlineData(CursorTarget.Object, TargetType.Neutral, true)]
    [InlineData(CursorTarget.Position, TargetType.Neutral, true)]
    [InlineData(CursorTarget.Object, TargetType.Harmful, false)]
    [InlineData(CursorTarget.Object, TargetType.Beneficial, false)]
    [InlineData(CursorTarget.Position, TargetType.Cancel, false)]
    public void OnlyAnswersNeutralServerPickCursors(CursorTarget cursor, TargetType type, bool accepted)
    {
        Assert.Equal(accepted, SupportChestPicker.IsPickCursor(cursor, type));
    }

    [Fact]
    public void ReplacesStalePotionSerialWithMatchingBackpackStack()
    {
        Client.UnitTestingActive = true;
        var world = new World();
        var pack = new Item(world) { Serial = 0x40000001 };
        var potion = new Item(world) { Serial = 0x40000002, Graphic = 0x0F0C, Container = pack.Serial };
        var heal = SupportClassPresets.Create(SupportClass.Thief).Find(a => a.Id == "thief.healpotion")!;
        heal.ItemSerial = 0x40000003;
        Assert.False(SupportAbilityRunner.ResolveHealPotion(heal, pack));
        Assert.Equal(0u, heal.ItemSerial);
        pack.Insert(pack.Items, potion);
        Assert.True(SupportAbilityRunner.ResolveHealPotion(heal, pack));
        Assert.Equal(potion.Serial, heal.ItemSerial);
        world.Clear();
    }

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

    [Theory]
    [InlineData(150, 2, 6)]
    [InlineData(100, 3, 6)]
    [InlineData(10, 10, 11)]
    public void RetreatClearsBothMeleeAndHidingRangeEvenWithShortAttackRange(int skill, int clear, int fallback)
    {
        var combat = new SupportCombatSettings { AttackRange = 1, MeleeDangerRange = 2, PreferredMinRange = 6 };
        Assert.Equal((clear, fallback), SupportHiding.RetreatRanges(skill, combat));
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
    public void ThrowInvalidatesPreviousAttackUntilRecoveryEnds()
    {
        var abilities = SupportClassPresets.Create(SupportClass.Thief);
        var throwAbility = abilities.Find(a => a.Role == SupportRole.AreaAttack)!;
        var request = new SupportAttackRequest(123);
        request.OnAbilityStarted(throwAbility, 1000 + throwAbility.RecoveryMs);

        Assert.Equal(0u, request.Target);
        Assert.Equal(1500L, request.ReadyAt);
    }

    [Fact]
    public void HealingDoesNotRestartAnExistingAttack()
    {
        var heal = SupportClassPresets.Create(SupportClass.Thief).Find(a => a.Role == SupportRole.LowHealth)!;
        var request = new SupportAttackRequest(123);
        request.OnAbilityStarted(heal, 1500);

        Assert.Equal(123u, request.Target);
        Assert.Equal(0L, request.ReadyAt);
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
