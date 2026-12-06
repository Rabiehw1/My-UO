using ClassicUO.Game.Data;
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
    [InlineData("repeating crossbow", "MendingOil")]
    [InlineData("studded leather tunic", "Tailoring")]
    [InlineData("studded gloves", "Tailoring")]
    [InlineData("leather gloves", "MendingOil")]
    [InlineData("pitchfork", "MendingOil")]
    [InlineData("pitch fork", "MendingOil")]
    [InlineData("war fork", "Blacksmithing")]
    [InlineData("dragon helm", "Blacksmithing")]
    [InlineData("dragon armor", "Blacksmithing")]
    [InlineData("fortified floppy hat", "Tailoring")]
    [InlineData("skullcap", "Tailoring")]
    [InlineData("club", "Carpentry")]
    [InlineData("unrecognized gear", "MendingOil")]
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

    [Theory]
    [InlineData("long sword", 0, "a Swift Paladin Sword Of The Void")]
    [InlineData("paladin sword", 0, null)]
    [InlineData("sword", 0, "Bane Of The Undead")]
    [InlineData("spear", 0, "A Pitchfork Of The Shadow Element")]
    [InlineData("spear", 0x0E87, null)]
    [InlineData("spear", 0x0E88, null)]
    [InlineData("long sword", 0x26CE, "a sword")]
    [InlineData("long sword", 0x26CF, "a sword")]
    public void RoutesGearWithoutAStandardRepairToMendingOil(string tileName, ushort graphic, string displayName)
    {
        Assert.Equal(RepairBagRun.Method.MendingOil, RepairBagRun.Classify(tileName, graphic, displayName));
    }

    [Theory]
    [InlineData("gold ring", Layer.Invalid, true)]
    [InlineData("jewel", Layer.Ring, true)]
    [InlineData("silver bracelet", Layer.Bracelet, true)]
    [InlineData("gold earrings", Layer.Earrings, true)]
    [InlineData("necklace", Layer.Neck, true)]
    [InlineData("platemail gorget", Layer.Neck, false)]
    [InlineData("ring mail tunic", Layer.Torso, false)]
    [InlineData("ringmail gloves", Layer.Gloves, false)]
    public void IdentifiesJewelryWithoutExcludingArmor(string tileName, Layer layer, bool expected)
    {
        Assert.Equal(expected, RepairBagRun.IsJewelry(tileName, layer));
    }

    [Fact]
    public void MendingOilUsesItsGraphicAndNeedsOnlyTheGearTarget()
    {
        Assert.True(RepairBagRun.MatchesSupply(0x3408, RepairBagRun.Method.MendingOil, tool: true));
        Assert.False(RepairBagRun.MatchesSupply(0x3407, RepairBagRun.Method.MendingOil, tool: true));
        Assert.False(RepairBagRun.MatchesSupply(0x3408, RepairBagRun.Method.MendingOil, tool: false));
        Assert.False(RepairBagRun.NeedsMaterialTarget(RepairBagRun.Method.MendingOil));
        Assert.True(RepairBagRun.NeedsMaterialTarget(RepairBagRun.Method.Blacksmithing));
        Assert.True(RepairBagRun.NeedsMaterialTarget(RepairBagRun.Method.Tailoring));
        Assert.True(RepairBagRun.NeedsMaterialTarget(RepairBagRun.Method.Carpentry));
    }

    [Theory]
    [InlineData("You cannot repair that item.", true)]
    [InlineData("That item can't be repaired.", true)]
    [InlineData("You have failed to repair the item.", true)]
    [InlineData("You repair the item.", false)]
    [InlineData("You cannot use this item.", false)]
    public void DetectsRepairRejections(string message, bool expected)
    {
        Assert.Equal(expected, RepairBagRun.IsRepairRejection(message));
    }
}
