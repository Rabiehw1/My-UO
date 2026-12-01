#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace ClassicUO.Game.Managers;

internal enum MageCraftTool { Spellbook, Mortar, HeatingStand }

internal sealed record MageCraftRecipe(string Name, MageCraftTool Tool, int Skill, string Materials,
    ushort StarterGraphic, string Starter, params string[] AlternateNames)
{
    private readonly string[] _names = new[] { Name }.Concat(AlternateNames).Select(Normalize).ToArray();

    internal bool Matches(string? text) => _names.Contains(Normalize(text), StringComparer.Ordinal);

    internal static string Normalize(string? text)
    {
        string plain = Regex.Replace(WebUtility.HtmlDecode(text ?? ""), "<[^>]*>", " ").ToLowerInvariant();
        plain = Regex.Replace(plain, @"^\s*\d+\s+", "");
        plain = Regex.Replace(plain, @"(?:^\s*(?:(?:a|an|the)\s+)?\[\s*level\s+\d+\s*\]\s*|\s*\[\s*by\b[^\]]*\]\s*$)", "");
        plain = plain.Replace("night sight", "nightsight").Replace("elixer", "elixir")
            .Replace("dragons blood", "dragon blood").Replace("dragon's blood", "dragon blood")
            .Replace("tamala", "tamla")
            .Replace("serpent’s", "serpent").Replace("serpent's", "serpent").Replace("serpent scales", "serpent scale").Replace("wyrm's heart", "wyrm heart").Replace("batwing", "bat wing");
        return string.Join(" ", Regex.Split(plain, "[^a-z0-9]+")
            .Where(word => word is not ("" or "a" or "an" or "the" or "potion" or "potions" or "scroll" or "scrolls" or "normal"))
            .Order(StringComparer.Ordinal));
    }
}

internal static class MageCraftRecipes
{
    internal const string GrandMageRefreshElixir = "Grand Mage Refresh Elixir";

    // Zuluhotel Omega Info Vault: skills/alchemy and skills/inscription.
    // The listed material amounts are before the shard's mage specialization discounts.
    internal static readonly MageCraftRecipe[] All =
    [
        new("Recall scroll", MageCraftTool.Spellbook, 60, "1 blank scroll; Recall in a Magery spellbook", 0x0E34, "Blank scroll", "Recall"),
        Mortar("Lesser Heal", 14, 0x0F85, "1 Ginseng"),
        Mortar("Heal", 60, 0x0F85, "4 Ginseng"),
        Mortar("Greater Heal", 85, 0x0F85, "9 Ginseng"),
        Mortar("Lesser Poison", 15, 0x0F88, "1 Nightshade"),
        Mortar("Poison", 50, 0x0F88, "4 Nightshade"),
        Mortar("Greater Poison", 90, 0x0F88, "12 Nightshade"),
        Mortar("Deadly Poison", 100, 0x0F88, "15 Nightshade"),
        Mortar("Lesser Explosion", 25, 0x0F8C, "3 Sulphurous Ash"),
        Mortar("Explosion", 70, 0x0F8C, "6 Sulphurous Ash"),
        Mortar("Greater Explosion", 90, 0x0F8C, "20 Sulphurous Ash"),
        Mortar("Lesser Agility", 10, 0x0F7B, "1 Blood Moss"),
        Mortar("Agility", 30, 0x0F7B, "3 Blood Moss"),
        Mortar("Greater Agility", 70, 0x0F7B, "9 Blood Moss"),
        Mortar("Refresh", 10, 0x0F7A, "1 Black Pearl"),
        Mortar("Full Refresh", 50, 0x0F7A, "9 Black Pearl", "Total Refresh"),
        Mortar("Lesser Strength", 10, 0x0F86, "1 Mandrake Root"),
        Mortar("Strength", 30, 0x0F86, "3 Mandrake Root"),
        Mortar("Greater Strength", 70, 0x0F86, "7 Mandrake Root"),
        Mortar("Night Sight", 10, 0x0F8D, "3 Spider Silk"),
        Mortar("Lesser Cure", 15, 0x0F84, "1 Garlic"),
        Mortar("Cure", 50, 0x0F84, "4 Garlic"),
        Mortar("Greater Cure", 90, 0x0F84, "9 Garlic"),
        Pagan("Invisibility", 90, "Executioner's Cap", "1 Night Sight potion, 3 Executioner's Cap"),
        Pagan("Phandel's Fine Intellect", 30, "Fertile Dirt", "1 Fertile Dirt, 1 Volcanic Ash"),
        Pagan("Phandel's Fabulous Intellect", 60, "Fertile Dirt", "2 Fertile Dirt, 3 Volcanic Ash"),
        Pagan("Phandel's Fantastic Intellect", 80, "Fertile Dirt", "5 Fertile Dirt, 7 Volcanic Ash"),
        Pagan("Lesser Mego Invulnerability", 30, "Serpent Scale", "1 Serpent Scale, 1 Ginseng"),
        Pagan("Mego Invulnerability", 50, "Serpent Scale", "4 Serpent Scale, 3 Ginseng"),
        Pagan("Greater Mego Invulnerability", 80, "Serpent Scale", "6 Serpent Scale, 5 Ginseng"),
        Pagan(GrandMageRefreshElixir, 130, "Blackmoor", "15 Blackmoor, 3 Amethyst"),
        Pagan("Homeric Might", 40, "Dragon Blood", "1 Dragon Blood, 1 Greater Strength potion"),
        Pagan("Greater Homeric Might", 75, "Dragon Blood", "4 Dragon Blood, 1 Greater Strength potion"),
        Pagan("Tamla Heal", 115, "Wyrm Heart", "1 Greater Heal potion, 3 Wyrm Heart, 2 Dragon Blood, 3 Star Sapphire"),
        Pagan("Taint's Minor Transmutation", 70, "Fertile Dirt", "2 Fertile Dirt, 3 Deadwood"),
        Pagan("Taint's Major Transmutation", 90, "Fertile Dirt", "5 Fertile Dirt, 3 Deadwood"),
        Pagan("Totem", 130, "Bat Wing", "2 Bat Wings, 5 Demon Bones, 6 Troll Hides"),
        Pagan("Elixir", 125, "Diamond", "1 Diamond, 1 Wyrm Heart"),
        Pagan("Dispel", 107, "Pumice", "4 Pumice, 1 Pig Iron, 2 Obsidian"),
        Pagan("Rebirth", 140, "Elixir", "1 Elixir, 2 Tamla Heal potions, 50 Bones, 50 Vials of Blood")
    ];

    private static readonly Dictionary<MageCraftRecipe, (MageCraftRecipe Recipe, int Quantity)[]> Dependencies =
        All.Where(recipe => recipe.Tool == MageCraftTool.HeatingStand).ToDictionary(
            recipe => recipe,
            recipe => recipe.Materials.Split(',', StringSplitOptions.TrimEntries)
                .Select(material =>
                {
                    int separator = material.IndexOf(' ');
                    int quantity = int.Parse(material.AsSpan(0, separator), CultureInfo.InvariantCulture);
                    string name = material[(separator + 1)..];
                    var ingredient = All.FirstOrDefault(candidate => candidate.Tool != MageCraftTool.Spellbook && candidate.Matches(name));
                    return (Recipe: ingredient, Quantity: quantity);
                })
                .Where(ingredient => ingredient.Recipe != null)
                .Select(ingredient => (ingredient.Recipe!, ingredient.Quantity))
                .ToArray());

    internal static (MageCraftRecipe Recipe, int Quantity)[] PotionIngredients(MageCraftRecipe recipe) =>
        Dependencies.GetValueOrDefault(recipe) ?? [];

    private static readonly Dictionary<string, MageCraftRecipe[]> HeatingRecipesByIngredient =
        All.Where(recipe => recipe.Tool == MageCraftTool.HeatingStand)
            .SelectMany(recipe => recipe.Materials.Split(',', StringSplitOptions.TrimEntries)
                .Select(material => (Name: MageCraftRecipe.Normalize(material[(material.IndexOf(' ') + 1)..]), Recipe: recipe)))
            .GroupBy(ingredient => ingredient.Name)
            .ToDictionary(group => group.Key, group => group.Select(ingredient => ingredient.Recipe).Distinct().ToArray());

    internal static MageCraftRecipe[] HeatingRecipesUsing(string ingredient) =>
        HeatingRecipesByIngredient.GetValueOrDefault(MageCraftRecipe.Normalize(ingredient)) ?? [];

    internal static string StarterFor(MageCraftRecipe recipe, bool live) => live ? recipe.Name switch
    {
        GrandMageRefreshElixir => "Amethyst",
        "Tamla Heal" => "Dragon Blood",
        _ => recipe.Starter
    } : recipe.Starter;

    private static MageCraftRecipe Mortar(string name, int skill, ushort reagent, string materials, params string[] aliases) =>
        new(name, MageCraftTool.Mortar, skill, materials, reagent, materials[(materials.IndexOf(' ') + 1)..], aliases);

    private static MageCraftRecipe Pagan(string name, int skill, string starter, string materials) =>
        new(name, MageCraftTool.HeatingStand, skill, materials, 0, starter);
}
