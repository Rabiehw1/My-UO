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

    internal string? PotionFamily { get; init; }
    internal int StarterAmount { get; init; }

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

    private sealed record MortarReagent(string Family, ushort Graphic, string Name);

    private static readonly MortarReagent Ginseng = new("heal", 0x0F85, "Ginseng");
    private static readonly MortarReagent Garlic = new("cure", 0x0F84, "Garlic");
    private static readonly MortarReagent BlackPearl = new("refresh", 0x0F7A, "Black Pearl");
    private static readonly MortarReagent BloodMoss = new("agility", 0x0F7B, "Blood Moss");
    private static readonly MortarReagent MandrakeRoot = new("strength", 0x0F86, "Mandrake Root");
    private static readonly MortarReagent SpiderSilk = new("night_sight", 0x0F8D, "Spider Silk");
    private static readonly MortarReagent Nightshade = new("poison", 0x0F88, "Nightshade");
    private static readonly MortarReagent SulphurousAsh = new("explosion", 0x0F8C, "Sulphurous Ash");

    internal static IReadOnlyList<string> PotionFamilies { get; } =
    [
        Ginseng.Family, Garlic.Family, BlackPearl.Family, BloodMoss.Family,
        MandrakeRoot.Family, SpiderSilk.Family, Nightshade.Family, SulphurousAsh.Family
    ];

    // Zuluhotel Omega Info Vault: skills/alchemy and skills/inscription.
    // The listed material amounts are before the shard's mage specialization discounts.
    internal static readonly MageCraftRecipe[] All =
    [
        new("Recall scroll", MageCraftTool.Spellbook, 60, "1 blank scroll; Recall in a Magery spellbook", 0x0E34, "Blank scroll", "Recall"),
        Mortar("Lesser Heal", 14, Ginseng, 1),
        Mortar("Heal", 60, Ginseng, 4),
        Mortar("Greater Heal", 85, Ginseng, 9),
        Mortar("Lesser Poison", 15, Nightshade, 1),
        Mortar("Poison", 50, Nightshade, 4),
        Mortar("Greater Poison", 90, Nightshade, 12),
        Mortar("Deadly Poison", 100, Nightshade, 15),
        Mortar("Lesser Explosion", 25, SulphurousAsh, 3),
        Mortar("Explosion", 70, SulphurousAsh, 6),
        Mortar("Greater Explosion", 90, SulphurousAsh, 20),
        Mortar("Lesser Agility", 10, BloodMoss, 1),
        Mortar("Agility", 30, BloodMoss, 3),
        Mortar("Greater Agility", 70, BloodMoss, 9),
        Mortar("Refresh", 10, BlackPearl, 1),
        Mortar("Full Refresh", 50, BlackPearl, 9, "Total Refresh"),
        Mortar("Lesser Strength", 10, MandrakeRoot, 1),
        Mortar("Strength", 30, MandrakeRoot, 3),
        Mortar("Greater Strength", 70, MandrakeRoot, 7),
        Mortar("Night Sight", 10, SpiderSilk, 3),
        Mortar("Lesser Cure", 15, Garlic, 1),
        Mortar("Cure", 50, Garlic, 4),
        Mortar("Greater Cure", 90, Garlic, 9),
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
        Pagan("Rebirth", 150, "Elixir", "1 Elixir, 2 Tamla Heal potions, 50 Bones, 50 Vials of Blood")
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

    private static MageCraftRecipe Mortar(string name, int skill, MortarReagent reagent, int amount, params string[] aliases) =>
        new(name, MageCraftTool.Mortar, skill, $"{amount} {reagent.Name}", reagent.Graphic, reagent.Name, aliases)
        {
            PotionFamily = reagent.Family,
            StarterAmount = amount
        };

    private static MageCraftRecipe Pagan(string name, int skill, string starter, string materials) =>
        new(name, MageCraftTool.HeatingStand, skill, materials, 0, starter);
}
