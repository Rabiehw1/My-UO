#nullable enable

using System;
using System.Globalization;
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

        profile.ShardSkillCaps ??= new();
        if (Merge(layout, lines, world.Player.Skills, profile.ShardSkillCaps))
            Apply(world);
    }

    // The shard displays unsigned whole points. Store tenths in Skill.CapFixed.
    private static bool Number(string? value, out int result) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result);

    internal static bool Merge(string layout, string[] lines, Skill[] skills, Dictionary<int, int> caps)
    {
        var ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (Skill skill in skills)
        {
            if (string.IsNullOrWhiteSpace(skill?.Name))
                continue;

            string name = skill.Name.Trim();
            if (!ids.TryAdd(name, skill.Index))
                ids[name] = -1; // Ambiguous client names cannot identify a skill.
        }

        var rows = new List<(int X, int Y, int Id)>();
        var values = new Dictionary<(int X, int Y), int>();
        foreach (Match match in TextCommand().Matches(layout))
        {
            if (!Number(match.Groups[3].Value, out int index) || index >= lines.Length ||
                !Number(match.Groups[1].Value, out int x) || !Number(match.Groups[2].Value, out int y))
                continue;

            string text = lines[index]?.Trim() ?? string.Empty;
            if (ids.TryGetValue(text, out int id) && id >= 0 && x <= int.MaxValue - CAP_OFFSET_X)
                rows.Add((x, y, id));
            else if (Number(text, out int cap) && cap <= ushort.MaxValue / 10)
                values[(x, y)] = cap * 10;
        }

        bool learned = false;
        foreach (var row in rows)
        {
            if (!values.TryGetValue((row.X + CAP_OFFSET_X, row.Y), out int value))
                continue;

            caps[row.Id] = value; // Last valid row wins. Missing/invalid rows keep the prior cap.
            learned = true;
        }

        return learned;
    }

    /// <summary>The learned cap for a skill, in tenths, or <paramref name="fallback"/> when none is known.</summary>
    /// <param name="skillId">Skill ID.</param>
    /// <param name="fallback">Cap to use otherwise.</param>
    /// <returns>Cap in tenths.</returns>
    public static ushort CapFor(int skillId, ushort fallback) =>
        ProfileManager.CurrentProfile?.ShardSkillCaps is { } caps && caps.TryGetValue(skillId, out int cap) && (uint)cap <= ushort.MaxValue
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
