#nullable enable
using System;
using System.Collections.Generic;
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
    private static readonly Regex NameMarkup = new(@"<[^>]+>|/c\[[^\]]*\]|/cd", IgnoreCase);
    private static readonly Regex NamePrefix = new(@"^(?:an?\s+|\d+\s+)", IgnoreCase);
    private static readonly Regex LowRank = new(@"\b(?:novice|apprentice|journeyman|adept)\b", IgnoreCase);
    private static readonly Regex HighStat = new(@"\b(?:warlord|king|magister|oracle|acrobat|escape artist)['’]s\b", IgnoreCase);
    private static readonly Regex Slayer = new(@"\bslayer\b", IgnoreCase);
    private static readonly Regex HighRank = new(@"\b(?:grandmaster|peerless)\b", IgnoreCase);
    private static readonly Regex Devastation = new(@"\bof\s+devastation\b", IgnoreCase);

    // Zuluhotel Omega Info Vault, GM Items. Match the full name because ordinary gear can share words with these items.
    private static readonly HashSet<string> GmItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "Zephyr Chainmail Coif",
        "Zephyr Chainmail Leggings",
        "Zephyr Chainmail Tunic",
        "Infernal Ringmail Tunic",
        "Infernal Ringmail Sleeves",
        "Infernal Ringmail Leggings",
        "Infernal Ringmail Gloves",
        "Bonearms of Terror",
        "Bonetunic of Terror",
        "Bonegloves of Terror",
        "Bonehelm of Terror",
        "Bonelegs of Terror",
        "Female Plate of Drakon",
        "Plate Helm of Drakon",
        "Platemail Arms of Drakon",
        "Platemail Legs of Drakon",
        "Platemail Gloves of Drakon",
        "Platemail Gorget of Drakon",
        "Platemail of Drakon",
        "Shield of Drakon",
        "Female Plate of Ryous",
        "Plate Helm of Ryous",
        "Platemail Arms of Ryous",
        "Platemail Legs of Ryous",
        "Platemail Gloves of Ryous",
        "Platemail Gorget of Ryous",
        "Platemail of Ryous",
        "Shield of Ryous",
        "Female Plate of Darkness",
        "Plate Helm of Darkness",
        "Platemail Arms of Darkness",
        "Platemail Legs of Darkness",
        "Platemail Gloves of Darkness",
        "Platemail Gorget of Darkness",
        "Platemail of Darkness",
        "Shield of Darkness",
        "Elven Female Plate",
        "Elven Plate Helm",
        "Elven Platemail Arms",
        "Elven Platemail Legs",
        "Elven Platemail Gloves",
        "Elven Platemail Gorget",
        "Elven Platemail",
        "Elven Shield",
        "Sage's Robe",
        "Stygian Robe",
        "Sylvian Studded Gorget",
        "Sylvian Studded Gloves",
        "Sylvian Studded Sleeves",
        "Sylvian Studded Leggings",
        "Sylvian Studded Tunic",
        "Sylvian Female Studded",
        "Sylvian Studded Cap",
        "Nagash's Staff of Sorcery",
        "Dreams Tainted Fury",
        "Dekeron's Thunder",
        "One Handed Dart Thrower of Amroth",
        "Scalpel of Trevize",
        "Lance of Lothian",
        "Spear of Renah",
        "Tjaldur's Staff of Haste",
        "Anubis's Mace of Death",
        "Omero's Pickaxe",
        "Erik's Big Basher",
        "Balthazaar's Chilling Scimitar",
        "Axe of Anias",
        "Katana of Kieri",
        "Bardiche of Lynx",
        "Xarafax's Axe",
        "Halberd of Alcatraz",
        "Enchanted Sword of Zulu",
        "Grark's Walking Stick",
        "Tekagi of Omega",
        "Deadly Sure Strike Shurikens",
        "Fishing Rod of Sacrifice",
        "Halberd of Alchetraz",
        "The Heartwood",
    };

    internal static readonly Color Orange = new(255, 141, 63);
    internal static readonly Color Gold = new(255, 211, 85);
    internal static readonly Color Cyan = new(101, 236, 255);
    internal static readonly Color Purple = new(216, 165, 255);

    internal sealed class Result(Color color)
    {
        internal Color Color { get; set; } = color;
    }

    private readonly Dictionary<string, ObservedName> _observedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _nameOrder = new();
    private sealed record ObservedName(Result Latest, Color? Previous, bool Conflicting);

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
            string name = NormalizeName(line[ResultPrefix.Length..]);
            Color? knownColor = ClassifyName(name);
            var result = new Result(knownColor ?? Color.White);
            Remember(name, result);
            if (knownColor.HasValue)
                return result;

            _pendingSpell = result;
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

    internal static Color? GetKnownAppearanceColor(ushort graphic, ushort hue) => (graphic, hue) switch
    {
        (0x27A8, 0x050C) => Orange, // The Heartwood
        (0x3D3D or 0x3D3E, 0x0000) => Gold, // Christmas Present
        _ => null
    };

    internal Color? GetGridColor(string? name, string? properties)
    {
        string key = NormalizeName(name);
        if (key.Length == 0)
            return null;
        if (ClassifyName(key) is { } known)
            return known;

        int? circle = null, chance = null;
        if (!string.IsNullOrEmpty(properties))
        {
            foreach (string line in properties.Split('\n'))
            {
                string clean = NameMarkup.Replace(line, "").Trim();
                if (ReadDetail(clean, "Circle:", out int value))
                    circle = value;
                else if (ReadDetail(clean, "Chance:", out value))
                    chance = value;
            }
        }

        if (circle.HasValue && chance.HasValue)
            return circle >= 8 && chance >= 60 ? Purple : Color.White;

        if (_observedNames.TryGetValue(key, out ObservedName? observed) && !observed.Conflicting &&
            (!observed.Previous.HasValue || observed.Previous.Value == observed.Latest.Color))
            return observed.Latest.Color;

        return null;
    }

    private static Color? ClassifyName(string name)
    {
        if (GmItems.Contains(name))
            return Orange;
        if (name.Equals("Christmas Present", StringComparison.OrdinalIgnoreCase))
            return Gold;
        if (LowRank.IsMatch(name))
            return Color.White;

        bool devastation = Devastation.IsMatch(name);
        if (HighStat.IsMatch(name) || (devastation && Slayer.IsMatch(name)))
            return Gold;
        if (devastation && HighRank.IsMatch(name))
            return Cyan;
        return null;
    }

    private static string NormalizeName(string? name) =>
        NamePrefix.Replace(NameMarkup.Replace(name ?? "", "").Trim(), "")
            .TrimEnd(',', '.').Trim().Replace('’', '\'');

    private void Remember(string name, Result result)
    {
        if (_observedNames.TryGetValue(name, out ObservedName? previous))
        {
            bool conflicting = previous.Conflicting ||
                (previous.Previous.HasValue && previous.Previous.Value != previous.Latest.Color);
            _observedNames[name] = new ObservedName(result, previous.Latest.Color, conflicting);
            return;
        }

        const int historyLimit = 512;
        if (_nameOrder.Count >= historyLimit)
            _observedNames.Remove(_nameOrder.Dequeue());

        _nameOrder.Enqueue(name);
        _observedNames.Add(name, new ObservedName(result, null, false));
    }

    private static bool ReadDetail(string line, string prefix, out int value)
    {
        value = 0;
        return line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(line[prefix.Length..].Trim().TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
