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
}
