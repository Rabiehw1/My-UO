#nullable enable

using System.Collections.Generic;
using System.Text.RegularExpressions;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.UI.Gumps;

namespace ClassicUO.Game.Managers;

/// <summary>
/// Learns the player's real skill caps from the shard's <c>.showcaps</c> window. Zulu Hotel Omega keeps caps
/// (130 plus power scrolls) in a script property and never sends them with the skill data, so the client would
/// otherwise show its default cap. Caps are saved per character and reapplied to every skill update.
/// </summary>
internal static partial class ShardSkillCaps
{
    #region Private members

    private const string SHOWCAPS_TITLE = "SKILL CAPS";

    // In the .showcaps window each cap sits this far right of its skill name, on the same row.
    private const int CAP_OFFSET_X = 125;

    #endregion

    #region Public methods

    /// <summary>Reads caps from a server gump when it is the .showcaps window; ignores any other gump.</summary>
    /// <param name="world">Game world with the player.</param>
    /// <param name="layout">Gump layout commands.</param>
    /// <param name="lines">Gump text lines.</param>
    public static void TryLearn(World world, string layout, string[] lines)
    {
        Profile? profile = ProfileManager.CurrentProfile;
        if (profile == null || world.Player == null || System.Array.IndexOf(lines, SHOWCAPS_TITLE) < 0)
            return;

        var texts = new List<(int X, int Y, string Text)>();
        foreach (Match match in TextCommand().Matches(layout))
        {
            int index = int.Parse(match.Groups[3].Value);
            if (index < lines.Length)
                texts.Add((int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), lines[index]));
        }

        // Skill rows are written in skill ID order; each name has its cap on the same row to its right.
        var caps = new Dictionary<int, int>();
        foreach ((int x, int y, string _) in texts)
        {
            foreach ((int capX, int capY, string capText) in texts)
            {
                if (capY == y && capX == x + CAP_OFFSET_X && int.TryParse(capText, out int cap))
                {
                    caps[caps.Count] = cap * 10;
                    break;
                }
            }
        }

        if (caps.Count == 0)
            return;

        profile.ShardSkillCaps = caps;
        Apply(world);
    }

    /// <summary>The learned cap for a skill, in tenths, or <paramref name="fallback"/> when none is known.</summary>
    /// <param name="skillId">Skill ID.</param>
    /// <param name="fallback">Cap to use otherwise.</param>
    /// <returns>Cap in tenths.</returns>
    public static ushort CapFor(int skillId, ushort fallback) =>
        ProfileManager.CurrentProfile?.ShardSkillCaps is { } caps && caps.TryGetValue(skillId, out int cap)
            ? (ushort)cap
            : fallback;

    #endregion

    #region Private methods

    /// <summary>Writes the learned caps onto the player's skills and refreshes an open skills window.</summary>
    private static void Apply(World world)
    {
        Skill[] skills = world.Player!.Skills;
        StandardSkillsGump? gump = UIManager.GetGump<StandardSkillsGump>();

        for (int i = 0; i < skills.Length; i++)
        {
            if (skills[i] == null)
                continue;

            skills[i].CapFixed = CapFor(i, skills[i].CapFixed);
            gump?.Update(i);
        }
    }

    [GeneratedRegex(@"\{\s*text\s+(\d+)\s+(\d+)\s+\d+\s+(\d+)\s*\}", RegexOptions.IgnoreCase)]
    private static partial Regex TextCommand();

    #endregion
}
