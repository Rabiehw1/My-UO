using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class RepairBagRunTests
{
    [Theory]
    [InlineData("platemail tunic", "Blacksmithing")]
    [InlineData("katana", "Blacksmithing")]
    [InlineData("robe", "Tailoring")]
    [InlineData("black staff", "Carpentry")]
    [InlineData("quarterstaff", "Carpentry")]
    [InlineData("repeating crossbow", "Unknown")]
    [InlineData("studded leather tunic", "Unknown")]
    [InlineData("club", "Unknown")]
    public void UsesTheRepairMethodForTheBaseItem(string tileName, string method)
    {
        Assert.Equal(method, RepairBagRun.Classify(tileName).ToString());
    }
}
