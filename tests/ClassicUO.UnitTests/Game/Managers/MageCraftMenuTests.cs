using System.Linq;
using ClassicUO.Game.Managers;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class MageCraftMenuTests
{
    [Theory]
    [InlineData("Greater Cure", "Cure potion (greater) (90 skill)", true)]
    [InlineData("Greater Cure", "<basefont color=#ffd088>Greater</basefont>", true)]
    [InlineData("Greater Cure", "Normal potion", false)]
    [InlineData("Greater Cure", "Lesser Cure", false)]
    [InlineData("Heal", "Normal", true)]
    [InlineData("Heal", "Tamla Heal", false)]
    [InlineData("Full Refresh", "Total Refresh - 9 Black Pearl", true)]
    [InlineData("Greater Mego Invulnerability", "Greater", false)]
    [InlineData("Greater Mego Invulnerability", "Mego Invulnerability (Greater)", true)]
    public void MatchesOnlyTheRequestedRecipeOrItsUnambiguousTier(string recipeName, string label, bool matches)
    {
        var recipe = MageCraftRecipes.All.Single(entry => entry.Name == recipeName);
        Assert.Equal(matches, MageCraftMenu.MatchesChoice(recipe, label));
    }

    [Theory]
    [InlineData("Zuluhotel Omega Beta", "Zuluhotel Omega", false)]
    [InlineData("ZuluHotel Omega", "ZHOmega Beta", true)]
    [InlineData("_", "ZHOmega Beta", false)]
    [InlineData("_", null, true)]
    public void IdentifiesLiveWithoutTreatingTheSharedHostAsBeta(string connected, string? profile, bool live)
    {
        Assert.Equal(live, MageCraftMenu.IsOmegaLive(connected, profile, null, "zuluhotelomega.dynu.net"));
    }

    [Fact]
    public void LiveLightPoisonDoesNotMatchTheNormalTier()
    {
        var lesser = MageCraftRecipes.All.Single(recipe => recipe.Name == "Lesser Poison");
        var normal = MageCraftRecipes.All.Single(recipe => recipe.Name == "Poison");

        Assert.True(MageCraftMenu.MatchesLiveChoice(lesser, "Light poison potion"));
        Assert.False(MageCraftMenu.MatchesLiveChoice(normal, "Light poison potion"));
        Assert.True(MageCraftMenu.IsRecordedPoisonType(lesser, 0x0F0A, 0));
        Assert.False(MageCraftMenu.IsRecordedPoisonType(lesser, 0x0F0A, 1));
        Assert.False(MageCraftMenu.IsRecordedPoisonType(normal, 0x0F0A, 0));
    }

    [Theory]
    [InlineData("[Level 4] Phandel's Fabulous Intellect [By Tiroc]", true)]
    [InlineData("[Level 5] Phandel’s Fabulous Intellect Potion", true)]
    [InlineData("[Level 5] Phandel's Fantastic Intellect [By Tiroc]", false)]
    public void MatchesPhandelRecipeIndependentlyOfItemLevel(string label, bool matches)
    {
        var recipe = MageCraftRecipes.All.Single(entry => entry.Name == "Phandel's Fabulous Intellect");
        Assert.Equal(matches, recipe.Matches(label));
    }
}
