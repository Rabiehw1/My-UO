using System.Linq;
using ClassicUO.Game.Managers.Trainer;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class AlchemyTrainerTests
{
    [Fact]
    public void At145AlchemyOnlyRebirthIsInTrainingRange()
    {
        var recipes = AlchemyTrainer.RecipesFor(1450, new TrainerSettings());

        Assert.Equal("Rebirth", Assert.Single(recipes).Name);
    }

    [Theory]
    [InlineData(1399, false)]
    [InlineData(1400, true)]
    [InlineData(1600, true)]
    [InlineData(1601, false)]
    public void OnlyOffersRecipesWithinTenPointsOfTheCurrentSkill(int skillFixed, bool offersRebirth)
    {
        var recipes = AlchemyTrainer.RecipesFor(skillFixed, new TrainerSettings());

        Assert.Equal(offersRebirth, recipes.Any(recipe => recipe.Name == "Rebirth"));
    }

    [Fact]
    public void At145AlchemyPausesWhenPaganPotionsAreDisabled()
    {
        var settings = new TrainerSettings { AlchemyPaganPotions = false };

        Assert.Empty(AlchemyTrainer.RecipesFor(1450, settings));
    }

    [Fact]
    public void PrefersTheClosestEnabledPotionAtLowerSkill()
    {
        var settings = new TrainerSettings { AlchemyPaganPotions = false, AlchemyFamilies = ["poison"] };

        Assert.Equal(new[] { "Greater Poison", "Deadly Poison" },
            AlchemyTrainer.RecipesFor(930, settings).Select(recipe => recipe.Name));
    }
}
