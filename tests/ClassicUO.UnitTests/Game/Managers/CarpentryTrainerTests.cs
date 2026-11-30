using ClassicUO.Game.Managers.Trainer;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public class CarpentryTrainerTests
{
    [Theory]
    [InlineData(939, 0x0000, 10, -1)]
    [InlineData(940, 0x0000, 10, 94)]
    [InlineData(969, 0x046C, 10, -1)]
    [InlineData(970, 0x046C, 10, 97)]
    [InlineData(1009, 0x0654, 10, -1)]
    [InlineData(1010, 0x0654, 10, 101)]
    [InlineData(1059, 0x0203, 10, -1)]
    [InlineData(1060, 0x0203, 10, 106)]
    [InlineData(1030, 0x0415, 9, -1)]
    [InlineData(1030, 0x0415, 10, 103)]
    [InlineData(1300, 0x048D, 10, 130)]
    [InlineData(1500, 0xFFFF, 10, -1)]
    public void RanksMeasuredWoodOnlyWhenSkillAndStockQualify(int skill, int hue, int amount, int rank) =>
        Assert.Equal(rank, PracticeTrainer.BlackStaffRank(skill, (ushort)hue, amount));
    [Theory]
    [InlineData("Sun (10000)", "Sun", 10000)]
    [InlineData("Silver Leaf (10000)", "Silverleaf", 10000)]
    [InlineData("Stormteal (10000)", "Storm Teal", 10000)]
    [InlineData("Doom (9991)", "Doom", 9991)]
    [InlineData("Cherry Log (10,000)", "Cherry", 10000)]
    [InlineData("Logs (30)", "", 30)]
    [InlineData("Orc Hide (50)", "Orc", 50)]
    public void ParsesBetaMaterialNamesWithOrWithoutItemSuffix(string row, string name, int count)
    {
        var material = BetaCraftTrainer.ParseMaterial(row);
        Assert.Equal((name, count), material);
    }
}
