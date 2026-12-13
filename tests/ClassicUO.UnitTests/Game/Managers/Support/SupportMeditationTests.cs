using ClassicUO.Game.Managers.Support;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers.Support;

public class SupportMeditationTests
{
    [Fact]
    public void TranceRunsFromStartLineToEndLine()
    {
        var meditation = new SupportMeditation();

        Assert.Null(meditation.OnSystemMessage("You enter a meditative trance.", 1_000));
        Assert.True(meditation.IsActive(2_000));
        Assert.False(meditation.CanStart(2_000));

        meditation.OnSystemMessage("You've lost your concentration.", 3_000);
        Assert.False(meditation.IsActive(3_001));
    }

    [Fact]
    public void NewTranceWaitsForTheShardCooldown()
    {
        var meditation = new SupportMeditation();
        meditation.OnSystemMessage("You enter a meditative trance.", 0);
        meditation.OnSystemMessage("You stop meditating.", 5_000);

        Assert.False(meditation.CanStart(20_000));
        Assert.True(meditation.CanStart(31_000));
    }

    [Fact]
    public void WaitLineDelaysTheNextTry()
    {
        var meditation = new SupportMeditation();

        Assert.Null(meditation.OnSystemMessage("You must wait some time before being able to meditate again.", 0));
        Assert.False(meditation.CanStart(5_000));
        Assert.True(meditation.CanStart(10_000));
    }

    [Fact]
    public void RefusalTheHelperCantFixIsReported()
    {
        var meditation = new SupportMeditation();

        Assert.NotNull(meditation.OnSystemMessage("You can't meditate with something in your hands.", 0));
        Assert.False(meditation.CanStart(30_000));
        Assert.True(meditation.CanStart(60_000));
    }

    [Fact]
    public void UnrelatedLinesChangeNothing()
    {
        var meditation = new SupportMeditation();

        Assert.Null(meditation.OnSystemMessage("You put the bandages on yourself.", 0));
        Assert.True(meditation.CanStart(0));
        Assert.False(meditation.IsActive(0));
    }

    [Fact]
    public void MysticArcherDrinksAPotionBeforeMeditating()
    {
        var abilities = SupportClassPresets.Create(SupportClass.MysticArcher);
        int potion = abilities.FindIndex(a => a.Role == SupportRole.LowMana && a.Action == SupportActionType.UseItem);
        int meditate = abilities.FindIndex(a => a.Role == SupportRole.LowMana && a.Action == SupportActionType.Meditate);

        Assert.True(potion >= 0 && meditate > potion);
    }
}
