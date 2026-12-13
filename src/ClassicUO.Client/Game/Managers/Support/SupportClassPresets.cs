#nullable enable

using System.Collections.Generic;
using ClassicUO.Game.Data;
using ClassicUO.Game.Managers.ShardSpells;

namespace ClassicUO.Game.Managers.Support;

/// <summary>
/// Default abilities per helper class. Adding a class: add it to <see cref="SupportClass" /> and a case here.
/// Ability <see cref="SupportAbility.Id" />s must stay stable once released, since saved settings refer to them.
/// </summary>
internal static class SupportClassPresets
{
    #region Public accessors

    /// <summary>
    /// Bumped when a class's default list changes in a way old saves can't just append to; saves below it get
    /// that class's list replaced once.
    /// </summary>
    public const int PRESET_VERSION = 1;

    /// <summary>Default mana or stamina % for the refresh potions.</summary>
    internal const int DEFAULT_REFRESH_PERCENT = 30;

    /// <summary>Song of Life's position in the Songs book (see ShardSpellCatalog).</summary>
    internal const int SONG_OF_LIFE_INDEX = 6;

    #endregion

    #region Private members

    /// <summary>Shard bandage time is 4.5 s; 4.7 s leaves a margin before the next one.</summary>
    private const int BANDAGE_TIME_MS = 4700;

    /// <summary>Nagash's staff, found by graphic and hue in the helper's hands or backpack.</summary>
    private const ushort NAGASH_STAFF_GRAPHIC = 0x13F9;

    private const ushort NAGASH_STAFF_HUE = 1950;

    /// <summary>Nagash's staff bless can only be used once every 30 minutes.</summary>
    private const int NAGASH_BLESS_MS = 30 * 60 * 1000;

    // Positions in their books (see ShardSpellCatalog), counted from 0.
    private const int ANTIDOTE_INDEX = 0;
    private const int ANGELIC_AURA_INDEX = 3;
    private const int NATURES_TOUCH_INDEX = 7;

    /// <summary>Grand Mage Refresh Elixir restores mana; every Refresh potion (plain, full, levelled) shares one
    /// graphic and restores stamina. The shard's drink delay is a few seconds; 10 s also avoids wasting potions.</summary>
    private const ushort MANA_REFRESH_GRAPHIC = 0x0EFC;

    private const ushort MANA_REFRESH_HUE = 0x0486;
    private const ushort STAMINA_REFRESH_GRAPHIC = 0x0F0B;
    private const ushort STAMINA_REFRESH_HUE = 0;

    /// <summary>Yellow heal potions: every plain and levelled heal potion shares the graphic; Tamla is hued.</summary>
    private const ushort HEAL_POTION_GRAPHIC = 0x0F0C;

    private const ushort HEAL_POTION_HUE = 0;
    private const ushort TAMLA_HEAL_HUE = 155;

    /// <summary>Default health % the Thief drinks a heal potion at.</summary>
    private const int HEAL_POTION_PERCENT = 70;

    /// <summary>Time the helper stands still after using Hiding, for the shard to reply.</summary>
    private const int HIDE_REPLY_MS = 1000;

    /// <summary>Wait between Hiding attempts.</summary>
    private const int HIDE_RETRY_MS = 5000;

    /// <summary>Deadly Sure Strike Shurikens: poisons everything around the thief, used from the backpack.</summary>
    private const ushort SHURIKEN_GRAPHIC = 0x27AC;

    private const ushort SHURIKEN_HUE = 0x0491;

    /// <summary>The shard's wait between shuriken throws.</summary>
    private const int SHURIKEN_COOLDOWN_MS = 45_000;

    /// <summary>The shard's reach is 3 tiles per Thief level; this is level 6.</summary>
    private const int SHURIKEN_RANGE = 18;
    private const int POTION_COOLDOWN_MS = 10000;

    /// <summary>Time the helper stands still after using Meditation, for the shard to reply.</summary>
    private const int MEDITATE_REPLY_MS = 1500;

    /// <summary>Wait after a failed meditation attempt; a successful one is throttled by the shard's own messages.</summary>
    private const int MEDITATE_RETRY_MS = 5000;

    #endregion

    #region Public methods

    internal static bool IsAngelicAura(SupportAbility ability) =>
        ability.Action == SupportActionType.CastShardSpell
        && ability.ShardBook == ShardSpellBook.Holy && ability.SpellId == ANGELIC_AURA_INDEX;

    internal static SupportTargetMode EffectiveTarget(SupportAbility ability) => ability switch
    {
        _ when IsAngelicAura(ability) => SupportTargetMode.None,
        { Action: SupportActionType.CastShardSpell, ShardBook: ShardSpellBook.Earth,
            SpellId: ANTIDOTE_INDEX, Target: SupportTargetMode.None } => SupportTargetMode.Patient,
        _ => ability.Target
    };

    public static bool CanAttack(SupportClass supportClass) => supportClass != SupportClass.Bard;

    /// <summary>Whether <paramref name="supportClass" /> takes on <paramref name="role" /> at all.</summary>
    /// <param name="supportClass">The helper's class.</param>
    /// <param name="role">The role to check.</param>
    /// <returns>False for roles the class never fills, e.g. a Thief healing others.</returns>
    public static bool CanUseRole(SupportClass supportClass, SupportRole role) => supportClass switch
    {
        SupportClass.Bard => role == SupportRole.Heal,
        SupportClass.Ranger => false,
        SupportClass.Thief => role is SupportRole.LowHealth or SupportRole.Hide or SupportRole.AreaAttack,
        _ => true
    };

    /// <summary>Builds a fresh copy of the default abilities for <paramref name="supportClass" />.</summary>
    /// <param name="supportClass">Class to build defaults for.</param>
    /// <returns>A new list the caller owns.</returns>
    public static List<SupportAbility> Create(SupportClass supportClass) => supportClass switch
    {
        SupportClass.Warrior => CreateWarrior(),
        SupportClass.Mage => CreateMage(),
        SupportClass.Ranger => [],
        SupportClass.MysticArcher => CreateMysticArcher(),
        SupportClass.BladeSinger => CreateBladeSinger(),
        SupportClass.Paladin => CreatePaladin(),
        SupportClass.Thief => CreateThief(),
        _ => CreateBard()
    };

    public static SupportClassSettings CreateSettings(SupportClass supportClass)
    {
        var settings = new SupportClassSettings { Class = supportClass, Abilities = Create(supportClass) };
        if (supportClass is SupportClass.Ranger or SupportClass.MysticArcher or SupportClass.Thief)
        {
            // Mystic Archers and Thieves shoot with bows and hang back a little further than Rangers.
            bool farArcher = supportClass != SupportClass.Ranger;
            settings.Follow = new SupportFollowSettings
            {
                FollowDistance = farArcher ? 5 : 4,
                MaxLeaderDistance = farArcher ? 9 : 8
            };
            settings.Combat = new SupportCombatSettings { PreferredMinRange = farArcher ? 6 : 5 };
        }
        else if (supportClass is SupportClass.BladeSinger or SupportClass.Paladin)
        {
            settings.Follow = new SupportFollowSettings();
            settings.Combat = new SupportCombatSettings { AttackRange = 1, KeepDistance = false };
        }

        return settings;
    }

    #endregion

    #region Private methods

    private static List<SupportAbility> CreateBard() =>
    [
        BookHeal("bard.healsong", "Song of Life", ShardSpellBook.Songs, SONG_OF_LIFE_INDEX, SupportTargetMode.None, 3000, 4000)
    ];

    internal static uint ConvertLegacyBardSong(SupportAgentSave settings, out int oldButton)
    {
        oldButton = 0;
        SupportAbility? oldSong = settings.Classes.Find(group => group.Class == SupportClass.Bard)?.Abilities
            .Find(ability => ability.Id == "bard.healsong" && ability.Action == SupportActionType.UseItemAndGumpButton);
        if (oldSong == null)
            return 0;

        uint serial = oldSong.ItemSerial;
        oldButton = oldSong.GumpButton;
        oldSong.Action = SupportActionType.CastShardSpell;
        oldSong.ShardBook = ShardSpellBook.Songs;
        oldSong.SpellId = SONG_OF_LIFE_INDEX;
        oldSong.Target = SupportTargetMode.None;
        oldSong.ItemSerial = 0;
        oldSong.GumpButton = 0;
        return serial;
    }

    private static List<SupportAbility> CreateWarrior() =>
    [
        new()
        {
            Id = "warrior.bandage",
            Name = "Bandage",
            Role = SupportRole.Heal,
            Action = SupportActionType.Bandage,
            Target = SupportTargetMode.Patient,
            CooldownMs = BANDAGE_TIME_MS
        }
    ];

    private static List<SupportAbility> CreateMage() =>
    [
        new()
        {
            Id = "mage.antidote",
            Name = "Antidote (Earth Book)",
            Role = SupportRole.Cure,
            Action = SupportActionType.CastShardSpell,
            Target = SupportTargetMode.Patient,
            ShardBook = ShardSpellBook.Earth,
            SpellId = ANTIDOTE_INDEX,
            CastTimeMs = 2000,
            RecoveryMs = 750
        },
        new()
        {
            Id = "mage.nagashbless",
            Name = "Bless (Nagash's staff)",
            Role = SupportRole.Bless,
            Action = SupportActionType.UseItem,
            Target = SupportTargetMode.Leader,
            ItemGraphic = NAGASH_STAFF_GRAPHIC,
            ItemHue = NAGASH_STAFF_HUE,
            CastTimeMs = 1000,
            RecoveryMs = 750,
            CooldownMs = NAGASH_BLESS_MS
        },
        new()
        {
            Id = "mage.angelicaura",
            Name = "Angelic Aura (Holy Book)",
            Role = SupportRole.Heal,
            Action = SupportActionType.CastShardSpell,
            Target = SupportTargetMode.None,
            ShardBook = ShardSpellBook.Holy,
            SpellId = ANGELIC_AURA_INDEX,
            CastTimeMs = 2000,
            RecoveryMs = 750
        }
    ];

    private static List<SupportAbility> CreateMysticArcher() =>
    [
        MagerySpell("mysticarcher.cure", "Cure", HealthBarQuickActions.MageryCure, SupportRole.Cure, 1250),
        BookHeal("mysticarcher.naturestouch", "Nature's Touch", ShardSpellBook.Earth, NATURES_TOUCH_INDEX, SupportTargetMode.Patient, 2000, 750),
        MagerySpell("mysticarcher.greaterheal", "Greater Heal", HealthBarQuickActions.MageryGreaterHeal, SupportRole.Heal, 1750),
        // Listed after the potion: the helper only meditates when it has no mana potion left.
        ManaRefresh("mysticarcher.manarefresh"),
        Meditate("mysticarcher.meditate")
    ];

    private static List<SupportAbility> CreateBladeSinger() =>
    [
        BookHeal("bladesinger.songoflife", "Song of Life", ShardSpellBook.Songs, SONG_OF_LIFE_INDEX, SupportTargetMode.None, 3000, 4000),
        MagerySpell("bladesinger.heal", "Heal", HealthBarQuickActions.MageryHeal, SupportRole.Heal, 1000),
        ManaRefresh("bladesinger.manarefresh"),
        StaminaRefresh("bladesinger.staminarefresh")
    ];

    private static List<SupportAbility> CreatePaladin() =>
    [
        BookHeal("paladin.angelicaura", "Angelic Aura", ShardSpellBook.Holy, ANGELIC_AURA_INDEX, SupportTargetMode.None, 2000, 750),
        ManaRefresh("paladin.manarefresh"),
        StaminaRefresh("paladin.staminarefresh")
    ];

    private static List<SupportAbility> CreateThief() =>
    [
        Potion("thief.tamlaheal", "Tamla heal potion", SupportRole.LowHealth, HEAL_POTION_GRAPHIC, TAMLA_HEAL_HUE, HEAL_POTION_PERCENT),
        Potion("thief.healpotion", "Heal potion", SupportRole.LowHealth, HEAL_POTION_GRAPHIC, HEAL_POTION_HUE, HEAL_POTION_PERCENT),
        new()
        {
            Id = "thief.hide",
            Name = "Hide",
            Role = SupportRole.Hide,
            Action = SupportActionType.Hide,
            Target = SupportTargetMode.None,
            CastTimeMs = HIDE_REPLY_MS,
            RecoveryMs = 250,
            CooldownMs = HIDE_RETRY_MS
        },
        new()
        {
            Id = "thief.shuriken",
            Name = "Shurikens",
            Role = SupportRole.AreaAttack,
            Action = SupportActionType.UseItem,
            Target = SupportTargetMode.None,
            ItemGraphic = SHURIKEN_GRAPHIC,
            ItemHue = SHURIKEN_HUE,
            Range = SHURIKEN_RANGE,
            RecoveryMs = 500,
            CooldownMs = SHURIKEN_COOLDOWN_MS
        }
    ];

    private static SupportAbility ManaRefresh(string id) =>
        Potion(id, "Mana refresh potion", SupportRole.LowMana, MANA_REFRESH_GRAPHIC, MANA_REFRESH_HUE);

    private static SupportAbility StaminaRefresh(string id) =>
        Potion(id, "Stamina refresh potion", SupportRole.LowStamina, STAMINA_REFRESH_GRAPHIC, STAMINA_REFRESH_HUE);

    /// <summary>Waits out the skill's reply; a failed attempt may retry after the cooldown.</summary>
    private static SupportAbility Meditate(string id) => new()
    {
        Id = id,
        Name = "Meditate",
        Role = SupportRole.LowMana,
        Action = SupportActionType.Meditate,
        Target = SupportTargetMode.None,
        CastTimeMs = MEDITATE_REPLY_MS,
        RecoveryMs = 500,
        CooldownMs = MEDITATE_RETRY_MS
    };

    private static SupportAbility Potion(
        string id,
        string name,
        SupportRole role,
        ushort graphic,
        ushort hue,
        int thresholdPercent = DEFAULT_REFRESH_PERCENT
    ) => new()
    {
        Id = id,
        Name = name,
        Role = role,
        Action = SupportActionType.UseItem,
        Target = SupportTargetMode.None,
        ItemGraphic = graphic,
        ItemHue = hue,
        ThresholdPercent = thresholdPercent,
        CooldownMs = POTION_COOLDOWN_MS,
        RecoveryMs = 500
    };

    private static SupportAbility MagerySpell(string id, string name, int spellId, SupportRole role, int castTimeMs) => new()
    {
        Id = id,
        Name = name,
        Role = role,
        Action = SupportActionType.CastSpell,
        Target = SupportTargetMode.Patient,
        SpellId = spellId,
        CastTimeMs = castTimeMs,
        RecoveryMs = 750
    };

    private static SupportAbility BookHeal(
        string id, string name, ShardSpellBook book, int spellIndex, SupportTargetMode target, int castTimeMs, int recoveryMs
    ) => new()
    {
        Id = id,
        Name = name,
        Role = SupportRole.Heal,
        Action = SupportActionType.CastShardSpell,
        Target = target,
        ShardBook = book,
        SpellId = spellIndex,
        CastTimeMs = castTimeMs,
        RecoveryMs = recoveryMs
    };

    #endregion
}
