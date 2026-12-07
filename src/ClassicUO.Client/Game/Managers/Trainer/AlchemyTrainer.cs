#nullable enable

using System;
using System.Linq;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;

namespace ClassicUO.Game.Managers.Trainer;

internal static class AlchemyTrainer
{
    private const int SkillIndex = 0;
    private const int DifficultyWindow = 100; // Skill values are in tenths.
    private static string? _lastIssue;

    internal static Skill? GetSkill(World world) => world.Player?.Skills.FirstOrDefault(skill => skill?.Index == SkillIndex);

    // Omega's Alchemy guide allows attempts up to ten points below the listed difficulty.
    internal static bool CanAttempt(MageCraftRecipe recipe, int skillFixed) => recipe.Skill * 10 - skillFixed <= DifficultyWindow;

    internal static MageCraftRecipe[] RecipesFor(int skillFixed, TrainerSettings settings) => MageCraftRecipes.All
        .Where(recipe => (recipe.Tool == MageCraftTool.HeatingStand && settings.AlchemyPaganPotions ||
                         recipe.PotionFamily is { } family && settings.AlchemyFamilies.Contains(family)) &&
                         CanAttempt(recipe, skillFixed) && skillFixed - recipe.Skill * 10 <= DifficultyWindow)
        .OrderBy(recipe => Math.Abs(recipe.Skill * 10 - skillFixed))
        .ThenByDescending(recipe => recipe.Skill)
        .ToArray();

    internal static bool Begin(World world, TrainerSettings settings, uint mortar)
    {
        if (GetSkill(world) is not { } skill || world.Player.IsDead)
            return false;

        if (skill.Lock != Lock.Up)
        {
            ReportIssue(world, TazLang.Get("trainer_alchemy_locked"));
            return false;
        }

        MageCraftRecipe[] recipes = RecipesFor(skill.ValueFixed, settings);
        if (recipes.Length != 0)
            return world.MageCraft.StartTraining(recipes, mortar);

        ReportIssue(world, TazLang.Get("trainer_alchemy_no_recipe"));
        return false;
    }

    internal static void ReportIssue(World world, string message)
    {
        if (_lastIssue == message)
            return;

        _lastIssue = message;
        GameActions.Print(world, message, Constants.HUE_WARN);
    }

    internal static void Reset() => _lastIssue = null;
}
