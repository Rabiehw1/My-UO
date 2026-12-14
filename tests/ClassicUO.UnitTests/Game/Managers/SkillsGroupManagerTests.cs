using System.Collections.Generic;
using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public class SkillsGroupManagerTests
{
    [Fact]
    public void OmegaMigrationRepairsExistingClassesAndPreservesOtherGroups()
    {
        var mage = new SkillsGroup { Name = "Mage", IsMaximized = true };
        mage.Add(25);
        mage.Add(49);
        var ranger = new SkillsGroup { Name = "Ranger" };
        ranger.Add(45);
        var unused = new SkillsGroup { Name = "Not Used" };
        var custom = new SkillsGroup { Name = "My skills" };
        custom.Add(50);
        List<SkillsGroup> groups = [mage, ranger, unused, custom];

        SkillsGroupManager.ApplyOmegaClassGroups(groups, 54);

        Assert.Equal(8, mage.Count);
        Assert.True(mage.IsMaximized);
        Assert.True(mage.Contains(25)); // Magery
        Assert.False(mage.Contains(49)); // Necromancy
        Assert.True(unused.Contains(49));
        Assert.Equal(8, ranger.Count);
        Assert.True(ranger.Contains(13)); // Cooking
        Assert.False(ranger.Contains(45)); // Mining
        Assert.False(unused.Contains(45)); // Mining now belongs to Crafter
        Assert.Single(groups.FindAll(group => group.Name == "Mage"));
        Assert.Equal(1, custom.Count);
        Assert.True(custom.Contains(50));
        int groupCount = groups.Count;
        SkillsGroupManager.ApplyOmegaClassGroups(groups, 54);
        Assert.Equal(groupCount, groups.Count);
    }
}
