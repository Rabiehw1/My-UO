#nullable enable

namespace ClassicUO.Game.Managers.Support;

/// <summary>
/// The shard's Hiding rules the helper needs to plan a hide: how far hostiles must be before the skill can work.
/// </summary>
/// <remarks>
/// Mirrors the shard's hiding script, which refuses while a hostile is within this range in line of sight. The
/// Thief class bonus shrinks the shard's range further, so this estimate errs on the safe side.
/// </remarks>
internal static class SupportHiding
{
    #region Public accessors

    /// <summary>Skill index of Hiding.</summary>
    public const int SKILL_ID = 21;

    #endregion

    #region Private members

    // Shard table: skill above SKILL_STEPS[i] → range RANGES[i]; below the last step the range is MAX_RANGE.
    private static readonly int[] SKILL_STEPS = [130, 110, 90, 75, 60, 45, 30, 15];
    private static readonly int[] RANGES = [1, 2, 3, 4, 5, 6, 8, 9];
    private const int MAX_RANGE = 10;

    #endregion

    #region Public methods

    internal static (int ClearRange, int FallbackRange) RetreatRanges(float skill, SupportCombatSettings combat)
    {
        int clear = System.Math.Max(BlockingRange(skill), combat.MeleeDangerRange);
        return (clear, System.Math.Max(clear + 1, combat.PreferredMinRange));
    }

    /// <summary>Tiles within which a hostile stops Hiding from working.</summary>
    /// <param name="hidingSkill">The helper's Hiding skill, e.g. 95.5.</param>
    /// <returns>A range from 1 to 10 tiles.</returns>
    public static int BlockingRange(float hidingSkill)
    {
        for (int i = 0; i < SKILL_STEPS.Length; i++)
        {
            if (hidingSkill > SKILL_STEPS[i])
                return RANGES[i];
        }

        return MAX_RANGE;
    }

    #endregion
}
