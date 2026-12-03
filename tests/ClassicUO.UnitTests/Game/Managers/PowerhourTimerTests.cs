using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class PowerhourTimerTests
{
    [Theory]
    [InlineData("Your personal Hunting powerhour is currently active!")]
    [InlineData("Your personal Hunting powerhour is\ncurrently active!")]
    public void ReadsThePersonalStatusAndItsFollowUp(string active)
    {
        var timer = new PowerhourTimer(null!);
        Assert.Null(timer.ReadStatus(active, 1000));
        Assert.Equal(("Hunting", 52), timer.ReadStatus("Remaining minutes left: 52", 1100));
        Assert.Null(timer.ReadStatus("No server-wide powerhour is currently active.", 1200));
        Assert.Null(timer.ReadStatus("Remaining minutes left: 52", 1300));
    }

    [Fact]
    public void ReadsCombinedResponsesButIgnoresServerWideTimes()
    {
        var timer = new PowerhourTimer(null!);
        Assert.Equal(("Crafting", 47),
            timer.ReadStatus("Your personal Crafting power hour is currently active!\nRemaining minutes left: 47", 1000));
        Assert.Null(timer.ReadStatus("Your personal Hunting powerhour is currently active!", 1100));
        Assert.Null(timer.ReadStatus("A server-wide powerhour is active. Remaining minutes left: 15", 1200));
        Assert.Null(timer.ReadStatus("Remaining minutes left: 15", 1300));
    }

    [Fact]
    public void ClearsAnInactivePersonalTimerAndRejectsExpiredFollowUps()
    {
        var timer = new PowerhourTimer(null!);
        Assert.Null(timer.ReadStatus("Your personal Hunting powerhour is currently active!", 1000));
        Assert.Null(timer.ReadStatus("Remaining minutes left: 52", 5000));
        Assert.Equal(("", 0), timer.ReadStatus("Your personal powerhour is not currently active.", 5500));
    }
}
