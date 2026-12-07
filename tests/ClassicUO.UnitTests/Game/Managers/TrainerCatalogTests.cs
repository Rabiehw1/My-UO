using System.Linq;
using ClassicUO.Game.Managers.Trainer;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class TrainerCatalogTests
{
    [Theory]
    [InlineData(TrainerClass.Bladesinger, "anatomy,enticement,provocation,musicianship,peacemaking")]
    [InlineData(TrainerClass.MysticArcher, "evaluating_intelligence,meditation,fishing,tracking")]
    [InlineData(TrainerClass.Paladin, "evaluating_intelligence,meditation")]
    public void HybridClassShowsTheExistingTrainersForItsSpecializedSkills(TrainerClass group, string expectedIds)
    {
        var skills = TrainerCatalog.SkillsForClass(group).ToArray();

        Assert.Equal(expectedIds.Split(','), skills.Select(skill => skill.Id));
        Assert.All(skills, skill => Assert.Same(TrainerCatalog.Find(skill.Id), skill));
    }
}
