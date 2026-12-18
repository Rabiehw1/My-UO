using System.Collections.Generic;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class ShardSkillCapsTests
{
    [Theory]
    [InlineData("6554")]
    [InlineData("-1")]
    [InlineData("1.1")]
    [InlineData("9999999999999999999999")]
    [InlineData("")]
    public void MergesOnlyValidRowsBySkill(string invalid)
    {
        Skill[] skills = [new("Alchemy", 0, true), new("Healing", 1, true), new("Hiding", 2, true)];
        var caps = new Dictionary<int, int> { [2] = 1250 };
        string[] lines = [" HEALING ", "130", "Alchemy", "0", "Healing", "6553", "Unknown", invalid, "Hiding"];
        string layout = "{ text 9999999999999 1 1 0 }{ text 1 1 0 888888888888 }";
        int row = 0;
        foreach (var (name, value) in new[] { (0,1), (2,3), (4,5), (6,1), (0,7), (8,7), (2,99) })
        {
            layout += $"{{ text 10 {row} 0 {name} }}{{ text 135 {row} 0 {value} }}";
            row++;
        }
        Assert.True(ShardSkillCaps.Merge(layout, lines, skills, caps));
        Assert.Equal(3, caps.Count);
        Assert.Equal(0, caps[0]);
        Assert.Equal(65530, caps[1]);
        Assert.Equal(1250, caps[2]);
    }
}
