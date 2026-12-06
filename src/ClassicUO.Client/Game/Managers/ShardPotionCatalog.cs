#nullable enable

using System;
using System.Collections.Generic;
using ClassicUO.Common.Enums;
using ClassicUO.Game.GameObjects;

namespace ClassicUO.Game.Managers;

/// <summary>A drinkable potion on the shard, told apart by its graphic and hue.</summary>
/// <param name="Key">Stable key saved in macros; never change it once released.</param>
/// <param name="Name">Name shown in the macro editor.</param>
/// <param name="Graphic">Bottle graphic.</param>
/// <param name="Hue">Bottle hue; 0 for an uncoloured bottle.</param>
internal sealed record ShardPotion(string Key, string Name, ushort Graphic, ushort Hue);

/// <summary>
/// The Zulu Hotel Omega potions the Use Potion macro can drink. Potions of different strength that share one bottle
/// (e.g. lesser, normal and greater heal) can't be told apart by graphic and hue, so they are one entry each.
/// </summary>
internal static class ShardPotionCatalog
{
    #region Public accessors

    /// <summary>Every potion, in the order the editor lists them.</summary>
    public static IReadOnlyList<ShardPotion> Potions { get; } =
    [
        new("heal", "Heal potion", 0x0F0C, 0),
        new("tamla", "Tamla Heal potion", 0x0F0C, 155),
        new("cure", "Cure potion", 0x0F07, 0),
        new("refresh", "Refresh potion (stamina)", 0x0F0B, 0),
        new("manarefresh", "Grand Mage Refresh Elixir (mana)", 0x0EFC, 0x0486),
        new("agility", "Agility potion", 0x0F08, 0),
        new("strength", "Strength potion", 0x0F09, 0),
        new("greaterhomeric", "Greater Homeric Might potion", 0x0EFC, 0),
        new("homeric", "Homeric Might potion", 0x0EFC, 133),
        new("intellect", "Phandel's Intellect potion", 0x0E2A, 0),
        new("greatermego", "Greater Mego Invulnerability potion", 0x0E2B, 0),
        new("mego", "Mego Invulnerability potion", 0x0E2B, 154),
        new("lessermego", "Lesser Mego Invulnerability potion", 0x0E2B, 654),
        new("dispel", "Dispel potion", 0x0F04, 1282),
        new("invisibility", "Invisibility potion", 0x0E29, 0),
        new("nightsight", "Nightsight potion", 0x0F06, 0),
        new("rebirth", "Rebirth potion", 0x0E28, 2453),
        new("explosion", "Explosion potion", 0x0F0D, 0),
        new("poison", "Poison potion", 0x0F0A, 0)
    ];

    #endregion

    #region Public methods

    /// <summary>Looks up a potion by its saved key.</summary>
    /// <param name="key">Key from a saved macro.</param>
    /// <returns>The potion, or null for an unknown key.</returns>
    public static ShardPotion? Find(string? key)
    {
        foreach (ShardPotion potion in Potions)
            if (string.Equals(potion.Key, key, StringComparison.Ordinal))
                return potion;

        return null;
    }

    /// <summary>The potion an old numeric Use Potion choice meant, so macros saved before keys still work.</summary>
    /// <param name="legacy">Sub-type saved by older clients.</param>
    /// <returns>The matching potion, or null where the shard has none (Confusion Blast).</returns>
    public static ShardPotion? FromLegacy(MacroSubType legacy) => legacy switch
    {
        MacroSubType.CurePotion => Find("cure"),
        MacroSubType.AgilityPotion => Find("agility"),
        MacroSubType.StrengthPotion => Find("strength"),
        MacroSubType.PoisonPotion => Find("poison"),
        MacroSubType.RefreshPotion => Find("refresh"),
        MacroSubType.HealPotion => Find("heal"),
        MacroSubType.ExplosionPotion => Find("explosion"),
        _ => null
    };

    /// <summary>Finds the potion in the player's hands or anywhere in their backpack.</summary>
    /// <param name="player">Player to search.</param>
    /// <param name="potion">Potion to look for.</param>
    /// <returns>A matching bottle, or null when there is none.</returns>
    public static Item? FindOn(PlayerMobile player, ShardPotion potion) =>
        player.FindItem(potion.Graphic, potion.Hue) ?? player.Backpack?.FindItem(potion.Graphic, potion.Hue);

    #endregion
}
