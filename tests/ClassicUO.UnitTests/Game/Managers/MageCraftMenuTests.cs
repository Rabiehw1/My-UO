using System.Linq;
using ClassicUO.Game.Managers;
using ClassicUO.Game.Managers.Trainer;
using Xunit;

namespace ClassicUO.UnitTests.Game.Managers;

public sealed class MageCraftMenuTests
{
    [Fact]
    public void MatchesRecordedBetaPotionAndJournalReplies()
    {
        var recipe = MageCraftRecipes.All.Single(entry => entry.Name == "Phandel's Fine Intellect");

        Assert.True(MageCraftMenu.IsRecordedBetaPotionAction(1, 0x0F0C, 0));
        Assert.False(MageCraftMenu.IsRecordedBetaPotionAction(2, 0x0F0C, 0));
        Assert.True(MageCraftMenu.IsBetaPotionMade(recipe, "You make Phandel's Fine Intellect and put it in your pack."));
        Assert.False(MageCraftMenu.IsBetaPotionMade(recipe, "You make Phandel's Fabulous Intellect and put it in your pack."));
        Assert.False(MageCraftMenu.IsBetaLoopFinished("Looping [1 more to go]."));
        Assert.True(MageCraftMenu.IsBetaLoopFinished("You finished looping."));
    }

    [Theory]
    [InlineData("Dragon's Blood (1) -- Dragon's Blood (9988 available)", "Dragon's Blood", 1, 9988)]
    [InlineData("Greater Strength Potion [2] -- Greater Strength Potion [1,250 available]", "Greater Strength Potion", 2, 1250)]
    [InlineData("Empty Bottle (1) -- Empty Bottle (0 available)", "Empty Bottle", 1, 0)]
    public void ReadsBetaShardMaterialAvailability(string row, string material, int required, int available)
    {
        Assert.Equal((material, required, available), MageCraftMenu.BetaMaterial(row).GetValueOrDefault());
    }

    [Theory]
    [InlineData("", 0x0F07, 2, true)]
    [InlineData("", 0x0F07, 3, false)]
    [InlineData("", 0x0E9B, 2, false)]
    [InlineData("Make a potion", 0x0F07, 2, true)]
    public void IdentifiesPotionActionInBetaToolMenu(string label, ushort art, int count, bool expected)
    {
        Assert.Equal(expected, MageCraftMenu.IsBetaMakePotion(label, art, count));
    }

    [Fact]
    public void EveryMortarRecipeHasAnAlchemyTrainingFamilyAndReagentAmount()
    {
        var families = new TrainerSettings().AlchemyFamilies;
        var recipes = MageCraftRecipes.All.Where(recipe => recipe.Tool == MageCraftTool.Mortar).ToArray();

        Assert.Equal("heal,cure,refresh,agility,strength,night_sight,poison,explosion", string.Join(",", families));
        Assert.All(families, family => Assert.Contains(recipes, recipe => recipe.PotionFamily == family));
        Assert.All(recipes, recipe =>
        {
            Assert.Contains(recipe.PotionFamily, families);
            Assert.True(recipe.StarterAmount > 0);
            Assert.Equal($"{recipe.StarterAmount} {recipe.Starter}", recipe.Materials);
        });
    }

    [Theory]
    [InlineData("Recall scroll", true, "Blank scroll")]
    [InlineData("Greater Strength", true, "Mandrake Root")]
    [InlineData("Greater Homeric Might", true, "Dragon Blood")]
    [InlineData("Grand Mage Refresh Elixir", true, "Amethyst")]
    [InlineData("Grand Mage Refresh Elixir", false, "Blackmoor")]
    public void ExposesTheStartingIngredientForRecipeTooltips(string name, bool live, string starter)
    {
        var recipe = MageCraftRecipes.All.Single(entry => entry.Name == name);
        Assert.Equal(starter, MageCraftRecipes.StarterFor(recipe, live));
    }

    [Theory]
    [InlineData("100 Serpent's Scales")]
    [InlineData("a Serpent’s Scale")]
    [InlineData("Serpent Scales")]
    public void RecognizesSerpentScaleIngredientTooltip(string label)
    {
        Assert.Equal(MageCraftRecipe.Normalize("Serpent Scale"), MageCraftRecipe.Normalize(label));
    }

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

    [Theory]
    [InlineData(true, 4, 0x20C3, 0, true)]
    [InlineData(false, 8, 0x209F, 0, true)]
    [InlineData(false, 4, 0x20C3, 0, false)]
    [InlineData(true, 4, 0x209F, 0, false)]
    [InlineData(true, 3, 0x20C3, 0, false)]
    [InlineData(false, 8, 0x209F, 1, false)]
    public void RecognizesRecordedRecallMenuRows(bool circle, int index, ushort graphic, ushort hue, bool matches)
    {
        Assert.Equal(matches, MageCraftMenu.IsRecordedRecallChoice(circle, index, graphic, hue));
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
    [InlineData(false, "Make what?", 1, true)]
    [InlineData(true, "Potions", 1, true)]
    [InlineData(false, "Potions", 2, true)]
    [InlineData(false, "Potions", 1, false)]
    [InlineData(true, "Make what?", 0, false)]
    public void ConfirmsSharedMenuFromItsSourceAndRecognizedChoices(bool owned, string title, int choices, bool expected)
    {
        Assert.Equal(expected, MageCraftMenu.ConfirmsSharedMenu(owned, MageCraftMenu.IsMakeWhatPrompt(title), choices));
    }

    [Theory]
    [InlineData("Dragon Blood", "Homeric Might,Greater Homeric Might,Tamla Heal")]
    [InlineData("Fertile Dirt", "Phandel's Fine Intellect,Phandel's Fabulous Intellect,Phandel's Fantastic Intellect,Taint's Minor Transmutation,Taint's Major Transmutation")]
    [InlineData("Serpent Scale", "Lesser Mego Invulnerability,Mego Invulnerability,Greater Mego Invulnerability")]
    [InlineData("Pig Iron", "Dispel")]
    public void IdentifiesHeatingRecipesSharingAnIngredient(string ingredient, string expected)
    {
        Assert.Equal(expected, string.Join(",", MageCraftRecipes.HeatingRecipesUsing(ingredient).Select(recipe => recipe.Name)));
    }

    [Fact]
    public void SelectsTheRequestedDragonBloodPotionByName()
    {
        var tamla = MageCraftRecipes.All.Single(recipe => recipe.Name == "Tamla Heal");
        var greater = MageCraftRecipes.All.Single(recipe => recipe.Name == "Greater Homeric Might");

        Assert.Equal("Dragon Blood", MageCraftRecipes.StarterFor(tamla, live: true));
        Assert.Equal("Wyrm Heart", MageCraftRecipes.StarterFor(tamla, live: false));
        Assert.True(MageCraftMenu.MatchesChoice(tamla, "Tamala Heal Potion"));
        Assert.True(MageCraftMenu.MatchesChoice(greater, "Greater Homeric Might"));
        Assert.False(MageCraftMenu.MatchesChoice(greater, "Homeric Might"));
        Assert.False(MageCraftMenu.MatchesChoice(greater, "Tamala Heal"));
    }

    [Theory]
    [InlineData("Invisibility", "Night Sight:1")]
    [InlineData("Homeric Might", "Greater Strength:1")]
    [InlineData("Greater Homeric Might", "Greater Strength:1")]
    [InlineData("Tamla Heal", "Greater Heal:1")]
    [InlineData("Rebirth", "Elixir:1,Tamla Heal:2")]
    [InlineData("Greater Heal", "")]
    [InlineData("Elixir", "")]
    public void FindsCraftablePotionIngredientsAndTheirQuantities(string recipeName, string expected)
    {
        var recipe = MageCraftRecipes.All.Single(candidate => candidate.Name == recipeName);

        Assert.Equal(expected, string.Join(",", MageCraftRecipes.PotionIngredients(recipe)
            .Select(ingredient => $"{ingredient.Recipe.Name}:{ingredient.Quantity}")));
    }

    [Theory]
    [InlineData("a [Level 2] Greater Strength Potion", true)]
    [InlineData("a [Level 2] Strength Potion", false)]
    public void MatchesGreaterStrengthIngredientWithArticleAndLevel(string label, bool matches)
    {
        Assert.Equal(matches, MageCraftRecipe.Normalize(label) == MageCraftRecipe.Normalize("Greater Strength potion"));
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
