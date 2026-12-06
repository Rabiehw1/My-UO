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
    [InlineData("studded leather tunic", "Tailoring")]
    [InlineData("studded gloves", "Tailoring")]
    [InlineData("leather gloves", "Unknown")]
    [InlineData("pitchfork", "Blacksmithing")]
    [InlineData("pitch fork", "Blacksmithing")]
    [InlineData("dragon helm", "Blacksmithing")]
    [InlineData("dragon armor", "Blacksmithing")]
    [InlineData("fortified floppy hat", "Tailoring")]
    [InlineData("skullcap", "Tailoring")]
    [InlineData("club", "Carpentry")]
    public void UsesTheRepairMethodForTheBaseItem(string tileName, string method)
    {
        Assert.Equal(method, RepairBagRun.Classify(tileName).ToString());
    }

    [Theory]
    [InlineData(0x2641)]
    [InlineData(0x2646)]
    [InlineData(0x2648)]
    [InlineData(0x2658)]
    public void IdentifiesDragonArmorFromBaseArt(ushort graphic)
    {
        Assert.Equal(RepairBagRun.Method.Blacksmithing, RepairBagRun.Classify("armor", graphic));
    }
}
