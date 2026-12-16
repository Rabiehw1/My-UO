using ClassicUO.Game.Data;
using ClassicUO.Game.Managers.Support;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Support;

public class SupportAgentCombatTests
{
    // Direction indexes: 0 = north, clockwise; 2 = east, 4 = south, 6 = west.
    private const int NORTH = 0;
    private const int EAST = 2;
    private const int SOUTH = 4;

    [Theory]
    [InlineData(NotorietyFlag.Enemy, true, true)]
    [InlineData(NotorietyFlag.Enemy, false, false)]
    [InlineData(NotorietyFlag.Murderer, true, true)]
    [InlineData(NotorietyFlag.Gray, false, true)]
    [InlineData(NotorietyFlag.Innocent, true, false)]
    public void CombatIncludesOrangeEnemiesUnderTheRedSetting(NotorietyFlag notoriety, bool attackRed, bool expected)
    {
        var combat = new SupportCombatSettings { AttackRed = attackRed, AttackGray = true };
        Assert.Equal(expected, SupportAgentManager.CanAttackNotoriety(notoriety, combat));
    }

    [Theory]
    [InlineData("follow me")]
    [InlineData("Follow me!")]
    [InlineData("  follow me please")]
    [InlineData("Bob, follow me")]
    [InlineData("bob follow me")]
    public void CommandAtTheStartIsAccepted(string spoken)
    {
        Assert.True(SupportAgentManager.IsCommand(spoken, "follow me", "Bob"));
    }

    [Theory]
    [InlineData("all follow me")]
    [InlineData("don't follow me")]
    [InlineData("follow mead")]
    [InlineData("Bobby follow me")]
    public void CommandInsideASentenceIsIgnored(string spoken)
    {
        Assert.False(SupportAgentManager.IsCommand(spoken, "follow me", "Bob"));
    }

    [Fact]
    public void OnlyLeaderCanPauseAndResumeAndOrdersAreIgnoredWhilePaused()
    {
        var settings = new SupportAgentSave { Enabled = true, LeaderSerial = 42 };
        var pause = new SupportPause();
        bool Receive(uint speaker, string text) => pause.AllowOtherCommands(settings, speaker, text, "Bob");

        Assert.False(Receive(43, "pause"));
        Assert.False(pause.Active);
        Assert.True(Receive(42, "Alice, pause"));
        Assert.False(pause.Active);
        Assert.False(Receive(42, "Bob, PAUSE!"));
        Assert.True(pause.Active);
        Assert.False(Receive(42, "follow me"));
        Assert.False(Receive(43, "resume"));
        Assert.True(pause.Active);
        Assert.False(Receive(42, "resume"));
        Assert.False(pause.Active);
        Assert.True(Receive(42, "heal me"));
        Assert.True(settings.Enabled);
    }

    [Fact]
    public void CustomPauseEndsWhenChangingLeaderOrDisablingCommands()
    {
        var settings = new SupportAgentSave { Enabled = true, LeaderSerial = 42 };
        settings.Commands.PauseCommand = "stand by";
        settings.Commands.ResumeCommand = "carry on";
        var pause = new SupportPause();
        pause.AllowOtherCommands(settings, 42, "stand by", "Bob");
        Assert.True(pause.Active);
        pause.AllowOtherCommands(settings, 42, "carry on", "Bob");
        Assert.False(pause.Active);
        pause.AllowOtherCommands(settings, 42, "stand by", "Bob");
        settings.LeaderSerial = 43;
        pause.Refresh(settings);
        Assert.False(pause.Active);
        pause.AllowOtherCommands(settings, 43, "stand by", "Bob");
        Assert.True(pause.Active);
        settings.Commands.Enabled = false;
        pause.Refresh(settings);
        pause.AllowOtherCommands(settings, 43, "stand by", "Bob");
        Assert.False(pause.Active);
    }

    [Fact]
    public void StoppingAndRestartingSupportClearsLeaderPause()
    {
        var settings = new SupportAgentSave { Enabled = true, LeaderSerial = 42 };
        var pause = new SupportPause();
        pause.AllowOtherCommands(settings, 42, "pause", "Bob");
        Assert.True(pause.Active);
        settings.Enabled = false;
        pause.Refresh(settings);
        settings.Enabled = true;
        pause.Refresh(settings);
        Assert.False(pause.Active);
        Assert.True(pause.AllowOtherCommands(settings, 42, "follow me", "Bob"));
    }

    [Fact]
    public void EmptyCommandNeverMatches()
    {
        Assert.False(SupportAgentManager.IsCommand("heal me", "  ", "Bob"));
    }

    [Fact]
    public void RetreatWithoutLeaderGoesStraightAway()
    {
        // Enemy just west of the helper: the farthest step is east.
        var plan = new RetreatPlan { PlayerX = 100, PlayerY = 100, EnemyX = 99, EnemyY = 100, Step = 4 };

        Assert.Equal(EAST, SupportAgentManager.PickRetreatDirection(plan, 0));
    }

    [Fact]
    public void RetreatStaysWithinReachOfTheLeader()
    {
        // Enemy to the west, leader 5 tiles west behind it: going east would end 9 tiles from the leader.
        var plan = new RetreatPlan
        {
            PlayerX = 100, PlayerY = 100,
            EnemyX = 99, EnemyY = 100,
            HasLeader = true, LeaderX = 95, LeaderY = 100, LeaderLimit = 8,
            Step = 4
        };

        // Sideways keeps the helper 5 tiles from the leader and out of melee.
        Assert.Contains(SupportAgentManager.PickRetreatDirection(plan, 0), new[] { NORTH, SOUTH });
    }

    [Fact]
    public void BlockedDirectionIsSkipped()
    {
        var plan = new RetreatPlan { PlayerX = 100, PlayerY = 100, EnemyX = 100, EnemyY = 99, Step = 4 };

        Assert.Equal(SOUTH, SupportAgentManager.PickRetreatDirection(plan, 0));
        Assert.NotEqual(SOUTH, SupportAgentManager.PickRetreatDirection(plan, 1 << SOUTH));
    }

    [Fact]
    public void CorneredHelperHasNoRetreat()
    {
        // Every direction away from the enemy is blocked; the rest lead into it.
        var plan = new RetreatPlan { PlayerX = 100, PlayerY = 100, EnemyX = 99, EnemyY = 100, Step = 4 };
        int awayDirections = (1 << NORTH) | (1 << 1) | (1 << EAST) | (1 << 3) | (1 << SOUTH);

        Assert.Equal(-1, SupportAgentManager.PickRetreatDirection(plan, awayDirections));
    }
}
