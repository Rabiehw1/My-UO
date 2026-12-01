#nullable enable
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using ClassicUO.Game.Data;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.Managers;

internal sealed class ItemIdLootColors
{
    internal const string ResultPrefix = "It appears to be ";
    private const int DetailTimeoutMs = 2000;
    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex LowRank = new(@"\b(?:novice|apprentice|journeyman|adept)\b", IgnoreCase);
    private static readonly Regex HighStat = new(@"\b(?:warlord|king|magister|oracle|acrobat|escape artist)['’]s\b", IgnoreCase);
    private static readonly Regex Slayer = new(@"\bslayer\b", IgnoreCase);
    private static readonly Regex HighRank = new(@"\b(?:grandmaster|peerless)\b", IgnoreCase);
    private static readonly Regex Devastation = new(@"\bof\s+devastation\b", IgnoreCase);

    internal static readonly Color Gold = new(255, 211, 85);
    internal static readonly Color Cyan = new(101, 236, 255);
    internal static readonly Color Purple = new(216, 165, 255);

    internal sealed class Result(Color color)
    {
        internal Color Color { get; set; } = color;
    }

    private Result? _pendingSpell;
    private int? _circle, _chance;
    private long _deadline;

    internal Result? Observe(string text, TextType type, bool enabled, long ticks)
    {
        if (!enabled)
        {
            _pendingSpell = null;
            return null;
        }

        if (type != TextType.SYSTEM)
            return null;

        string line = text.Trim();
        if (line.StartsWith(ResultPrefix, StringComparison.OrdinalIgnoreCase))
        {
            _pendingSpell = null;
            string name = line[ResultPrefix.Length..];
            if (LowRank.IsMatch(name))
                return new Result(Color.White);

            bool devastation = Devastation.IsMatch(name);
            if (HighStat.IsMatch(name) || (devastation && Slayer.IsMatch(name)))
                return new Result(Gold);
            if (devastation && HighRank.IsMatch(name))
                return new Result(Cyan);

            _pendingSpell = new Result(Color.White);
            _circle = _chance = null;
            _deadline = ticks + DetailTimeoutMs;
            return _pendingSpell;
        }

        if (_pendingSpell == null)
            return null;
        if (ticks > _deadline)
        {
            _pendingSpell = null;
            return null;
        }

        if (ReadDetail(line, "Circle:", out int circle))
            _circle = circle;
        else if (ReadDetail(line, "Chance:", out int chance))
            _chance = chance;
        else
        {
            _pendingSpell = null;
            return null;
        }

        if (_circle.HasValue && _chance.HasValue)
        {
            if (_circle >= 8 && _chance >= 60)
                _pendingSpell.Color = Purple;
            _pendingSpell = null;
        }

        return null;
    }

    private static bool ReadDetail(string line, string prefix, out int value)
    {
        value = 0;
        return line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(line[prefix.Length..].Trim().TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
