#nullable enable

using System;
using System.Collections.Generic;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using ClassicUO.Game.Managers.ShardSpells;
using ClassicUO.Utility;
using ClassicUO.Utility.Logging;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.Managers.Support;

/// <summary>
/// Plays the logged-in character as a helper: keeps the leader and friends alive with its class's abilities, saves
/// itself when badly hurt, follows the leader, answers spoken commands and fights nearby enemies.
/// </summary>
/// <remarks>
/// Each tick takes the first matching step, in priority order:
/// emergency → recovery → spoken commands → cure → heal → buff → catch up with leader → fight → follow.
/// While an ability is being cast the helper stands still and only an emergency can interrupt. During the
/// ability's recovery no other ability starts, but the helper keeps following, fighting and listening.
/// Driven from GameScene.Update() on the game thread; settings are read every tick, so tab edits apply at once.
/// </remarks>
internal sealed class SupportAgentManager : IDisposable
{
    #region Public accessors

    /// <summary>The agent for the current game session; created on first use.</summary>
    public static SupportAgentManager Instance
    {
        get
        {
            field ??= new SupportAgentManager();
            return field;
        }
        private set;
    }

    /// <summary>Settings of the logged-in character, loaded on first use.</summary>
    public SupportAgentSave Settings => _settings ??= LoadSettings();

    internal static bool UsesOmegaRangerRules(World? world) =>
        Launcher.ClientLauncher.IsOmegaShard(world?.ServerName)
        && Instance.Settings.Class == SupportClass.Ranger;

    #endregion

    #region Private members

    /// <summary>Decision cadence. Decisions only read state the client already holds, so this costs no traffic.</summary>
    private const int TICK_MS = 100;

    /// <summary>When the leader moves this far from where the helper is walking to, the walk is redirected.</summary>
    private const int FOLLOW_REPATH_TILES = 2;

    /// <summary>Bandages only reach patients this close.</summary>
    private const int BANDAGE_RANGE = 2;

    /// <summary>
    /// The helper and the leader are healed before friends who are up to this many health % better off, so a
    /// friend much closer to death still comes first.
    /// </summary>
    private const int PRIORITY_HEAL_BONUS = 15;

    /// <summary>Below this health % a poisoned patient is healed before being cured, since a cure can fail.</summary>
    private const int POISONED_HEAL_FIRST_PERCENT = 50;

    /// <summary>Attack requests sent to one enemy without the server confirming before it is skipped.</summary>
    private const int MAX_ATTACK_ATTEMPTS = 3;

    /// <summary>How long an enemy that never confirmed an attack (behind a wall, not attackable) is skipped.</summary>
    private const int IGNORE_ENEMY_MS = 30000;

    /// <summary>Back-offs within <see cref="KITE_WINDOW_MS" /> that mean the enemy keeps catching up.</summary>
    private const int KITE_LIMIT = 3;

    private const int KITE_WINDOW_MS = 10000;

    /// <summary>After <see cref="KITE_LIMIT" /> back-offs the helper stands and shoots this long instead.</summary>
    private const int HOLD_GROUND_MS = 6000;

    private const int RETREAT_REPATH_MS = 500;

    /// <summary>Each retreat walks at least this far, so it isn't a single shuffle step.</summary>
    private const int MIN_RETREAT_STEP = 2;

    /// <summary>Directions tried per retreat when the best ones are blocked; each try runs the pathfinder.</summary>
    private const int MAX_RETREAT_TRIES = 3;

    /// <summary>Unit steps of the eight compass directions, clockwise from north.</summary>
    private static readonly sbyte[] DIRECTION_X = [0, 1, 1, 1, 0, -1, -1, -1];

    private static readonly sbyte[] DIRECTION_Y = [-1, -1, 0, 1, 1, 1, 0, -1];

    private readonly World _world;
    private readonly SupportAbilityRunner _runner;
    private readonly SupportStatus _status;
    private readonly SupportChestPicker _chestPicker;
    private readonly List<Mobile> _group = new();
    private readonly RangerPetOrder _petOrder = new();
    private readonly SupportMeditation _meditation = new();
    // Cached so sorting the group each tick allocates nothing.
    private readonly Comparison<Mobile> _healOrder;
    // Enemies whose attacks were never confirmed, with when they may be tried again.
    private readonly Dictionary<uint, long> _ignoredEnemies = new();

    private SupportAgentSave? _settings;
    private long _nextTick;
    // Stand still and start nothing (except an emergency) until _castUntil; start no ability until _abilityReadyAt.
    private long _castUntil;
    private long _abilityReadyAt;

    // Where the current follow walk is heading, to notice when the leader has moved on.
    private int _followTargetX;
    private int _followTargetY;
    private long _lastAttack;
    private SupportAttackRequest _attackRequest;
    private SupportWeaponSwitch _weaponSwitch;
    private int _attackAttempts;
    private bool _attackConfirmed;
    // Kiting: a back-off episode starts when an enemy reaches the helper after it had made a gap.
    private bool _backingOff;
    private Point? _combatRetreatDestination;
    private int _backOffCount;
    private long _backOffWindowStart;
    private long _holdGroundUntil;
    private long _nextRetreatPath;
    private long _nextFollowPath;
    private uint _retreatEnemy;
    private int _retreatX, _retreatY;
    private long _warModeRetryAt;

    internal bool IsUsingAbility => _wasEnabled && Settings.Enabled
        && (Time.Ticks < _castUntil || _runner.IsWaiting || _chestPicker.IsWaitingForCursor);
    internal bool IsWaitingForPetCursor => _petOrder.IsWaitingForCursor(Time.Ticks);

    private long _followOverrideUntil;
    private uint _currentEnemy;
    private bool _retreating;
    private bool _wasEnabled;
    private readonly SupportPause _pause = new();
    private bool _warModeByAgent;

    // Set by spoken commands from the leader, consumed on the next tick.
    private bool _followRequested;
    private bool _healRequested;
    private bool _blessRequested;

    #endregion

    #region Ctor

    private SupportAgentManager()
    {
        _world = World.Instance;
        _status = new SupportStatus(_world, () => Settings.ShowStatusOverhead);
        _chestPicker = new SupportChestPicker(_world, _status);
        _healOrder = CompareHealNeed;
        _runner = new SupportAbilityRunner(_world, name => _status.Problem("nogump:" + name, TazLang.Get("supportagent_status_nogump", [name])));
        EventSink.MessageReceived += OnMessageReceived;
        EventSink.RawMessageReceived += OnRawMessageReceived;
    }

    #endregion

    #region Public methods

    internal bool ToggleEnabled()
    {
        SupportAgentSave settings = Settings;
        settings.Enabled = !settings.Enabled;
        _pause.Refresh(settings);
        settings.Save();
        return settings.Enabled;
    }

    /// <summary>Runs the agent. Call every frame; decisions are throttled to <see cref="TICK_MS" />.</summary>
    public void Update()
    {
        long now = Time.Ticks;

        if (now < _nextTick)
            return;

        _nextTick = now + TICK_MS;

        PlayerMobile? player = _world.Player;

        if (!_world.InGame || player == null)
            return;

        SupportAgentSave settings = Settings;

        _pause.Refresh(settings);
        if (!settings.Enabled || player.IsDead)
        {
            if (_wasEnabled)
                Stop(player);

            return;
        }

        _runner.Update(now);
        _wasEnabled = true;
        Tick(player, settings, now);
    }

    /// <summary>Makes <paramref name="leader" /> the character to follow, protect and obey, and saves.</summary>
    /// <param name="leader">The new leader.</param>
    public void SetLeader(Mobile leader)
    {
        Settings.LeaderSerial = leader.Serial;
        Settings.LeaderName = leader.Name ?? "";
        Settings.Save();
        _currentEnemy = 0;
        _runner.Reset();
        _healRequested = _blessRequested = _followRequested = false;
    }

    /// <summary>Switches the helper to <paramref name="supportClass" /> and drops pending work of the old class.</summary>
    /// <param name="supportClass">The new class.</param>
    public void SetClass(SupportClass supportClass)
    {
        Settings.Class = supportClass;
        _weaponSwitch = default;
        _attackRequest = default;
        _runner.Reset();
        _healRequested = _blessRequested = false;
        _petOrder.Reset();
    }

    internal Mobile? RangerPet => Settings.RangerPetSerial != 0
        && _world.Mobiles.Get(Settings.RangerPetSerial) is { IsRenamable: true, IsDestroyed: false, IsDead: false } pet
        ? pet : null;

    internal bool SetRangerPet(Mobile pet)
    {
        if (!pet.IsRenamable || pet.IsDestroyed || pet.IsDead || string.IsNullOrWhiteSpace(pet.Name))
            return false;

        Settings.RangerPetSerial = pet.Serial;
        Settings.RangerPetName = pet.Name;
        Settings.Save();
        _petOrder.Reset();
        return true;
    }

    internal string OverviewStatus()
    {
        SupportAgentSave settings = Settings;
        if (!_world.InGame || _world.Player == null)
            return TazLang.Get("supportagent_overview_offline");
        if (_world.Player.IsDead)
            return TazLang.Get("supportagent_overview_dead");
        if (settings.Enabled && _pause.Active)
            return TazLang.Get("supportagent_paused");
        if (settings.Enabled && _retreating)
            return TazLang.Get("supportagent_overview_retreat");
        if (settings.FollowingLeader && _world.Mobiles.Get(settings.LeaderSerial) is not { IsDestroyed: false, IsDead: false })
            return TazLang.Get("supportagent_overview_leader_away");

        foreach (SupportAbility ability in settings.GetClassSettings(settings.Class).Abilities)
        {
            if (ability.Enabled && ability.Action == SupportActionType.CastShardSpell
                && ShardSpellCatalog.GetSpell(ability.ShardBook, ability.SpellId) != null
                && ShardSpellCaster.Instance.GetBookSerial(ability.ShardBook) == 0)
                return TazLang.Get("supportagent_overview_book", [ShardSpellCatalog.Get(ability.ShardBook).Name]);
        }

        if (settings.Class == SupportClass.Ranger && settings.RangerPetEnabled && RangerPet == null)
            return TazLang.Get("supportagent_overview_pet");
        if (settings.Enabled && (Time.Ticks < _castUntil || _runner.IsWaiting))
            return TazLang.Get("supportagent_overview_ability");
        if (settings.Enabled && _currentEnemy != 0 && _world.Mobiles.Get(_currentEnemy) is { IsDead: false, IsDestroyed: false } enemy)
            return TazLang.Get("supportagent_status_attacking", [MobileName(enemy)]);
        if (settings.Enabled && settings.ActiveFollow.Enabled && settings.LeaderSerial != 0 && _world.Player.Pathfinder.AutoWalking)
            return TazLang.Get("supportagent_overview_following", [settings.LeaderName]);
        if (settings.LeaderSerial == 0)
            return TazLang.Get(settings.Enabled ? "supportagent_overview_running_no_leader" : "supportagent_overview_no_leader");

        return TazLang.Get(settings.Enabled ? "supportagent_overview_running" : "supportagent_overview_ready");
    }

    internal void OnPetOrderCursor(CursorTarget cursor, TargetType targetType, bool claimed)
    {
        if (_pause.Active || claimed || !_petOrder.IsWaitingForCursor(Time.Ticks) || !_world.TargetManager.IsTargeting
            || !TargetManager.IsLiveServerCursor(cursor, targetType)
            || targetType is not (TargetType.Harmful or TargetType.Neutral)
            || _settings is not { Enabled: true, Class: SupportClass.Ranger, RangerPetEnabled: true } settings
            || _retreating || _followRequested || Time.Ticks < _followOverrideUntil
            || !settings.ActiveCombat.Enabled || _currentEnemy != _petOrder.Enemy
            || _world.Player is not { IsDead: false } player || RangerPet?.Serial != _petOrder.Pet
            || _world.Mobiles.Get(_petOrder.Enemy) is not { } enemy
            || !IsValidEnemy(enemy, player, settings.LeaderSerial, settings.ActiveCombat))
            return;

        _world.TargetManager.Target(enemy.Serial, preserveAutoTarget: true);
        if (!_world.TargetManager.IsTargeting)
            _petOrder.Complete();
    }

    internal bool TryChestCursor(CursorTarget cursor, TargetType targetType)
    {
        if (_pause.Active || !_chestPicker.IsWaitingForCursor || _settings is not { Enabled: true, Class: SupportClass.Thief } settings
            || _world.Player is not { IsDead: false } player)
            return false;

        Mobile? leader = GetLeader(settings);
        long now = Time.Ticks;
        return _chestPicker.TryCursor(cursor, targetType, player, settings, leader,
            ChestApproachInterrupted(player, settings, leader, now), now);
    }

    /// <summary>Saves settings and detaches from game events; called when the game scene unloads.</summary>
    public void Dispose()
    {
        EventSink.MessageReceived -= OnMessageReceived;
        EventSink.RawMessageReceived -= OnRawMessageReceived;
        _settings?.Save();
        Instance = null!;
    }

    #endregion

    #region Private methods

    private void Tick(PlayerMobile player, SupportAgentSave settings, long now)
    {
        SupportClassSettings classSettings = settings.GetClassSettings(settings.Class);
        if (_pause.Active)
        {
            // Leave the leader out of survival decisions so a hidden helper stays put.
            if (_warModeByAgent)
                SetWarMode(player, false);
            if (!HandleEmergency(player, settings, classSettings, null, now))
                MaintainOwnHealth(player, settings, classSettings, now);
            return;
        }

        Mobile? leader = GetLeader(settings);
        bool chestInterrupted = ChestApproachInterrupted(player, settings, leader, now);
        _chestPicker.CheckApproach(player, settings, leader, chestInterrupted, now);

        bool canAttack = SupportClassPresets.CanAttack(settings.Class);
        if (!canAttack)
            SetWarMode(player, false);

        if (HandleEmergency(player, settings, classSettings, leader, now))
            return;

        // Mid-cast: hold still so the song or spell isn't interrupted. Commands wait for the next tick.
        if (now < _castUntil || _runner.IsWaiting)
            return;

        if (HandleCommands(player, settings, classSettings, leader, now))
            return;

        if (classSettings.Abilities.Count > 0)
        {
            BuildGroup(player, leader, settings);
            if (TryCure(player, classSettings, leader, now) || TryHeal(player, settings, classSettings, leader, now)
                || TryBuff(player, classSettings, leader, now) || TryRefresh(player, classSettings, leader, now)
                || TryUseRole(classSettings, SupportRole.AreaAttack, player, leader, null, now))
                return;
        }

        // With a leader set but out of sight, wait for them rather than wander off fighting.
        if (settings.FollowingLeader && leader == null)
        {
            EndCombatRetreat(player);
            StopMoving(player);
            SetWarMode(player, false);
            _status.Problem("leader", TazLang.Get("supportagent_status_noleader"));
            return;
        }

        if (HoldMeditation(player, settings, leader, canAttack, now))
            return;

        if (settings.FollowingLeader && leader != null && (now < _followOverrideUntil || leader.Distance > settings.ActiveFollow.MaxLeaderDistance))
        {
            EndCombatRetreat(player);
            _currentEnemy = 0;
            SetWarMode(player, false);
            FollowLeader(player, leader, settings);
            return;
        }

        if (canAttack && settings.ActiveCombat.Enabled && Fight(player, leader, settings, now))
            return;

        EndCombatRetreat(player);
        _currentEnemy = 0;
        SetWarMode(player, false);

        if (settings.Class == SupportClass.Thief && !chestInterrupted
            && !Trainer.TrainerSkillUser.CursorBusy(_world) && !AutoSkinningManager.Instance.IsWaitingForCursor
            && !IsWaitingForAnotherHeal && !BandageManager.Instance.IsBandaging && !player.IsCasting
            && !ShardSpellCaster.Instance.IsCasting && !Client.Game.UO.GameCursor.ItemHold.Enabled
            && _chestPicker.Update(player, settings, leader, now))
            return;

        if (leader != null)
            FollowLeader(player, leader, settings);
    }

    private Mobile? GetLeader(SupportAgentSave settings) =>
        settings.LeaderSerial != 0 && _world.Mobiles.Get(settings.LeaderSerial) is { IsDestroyed: false } leader
            ? leader : null;

    private bool ChestApproachInterrupted(PlayerMobile player, SupportAgentSave settings, Mobile? leader, long now) =>
        _retreating || (settings.FollowingLeader && (_followRequested || now < _followOverrideUntil))
        || (settings.Emergency.Enabled && HealthPercent(player) <= settings.Emergency.EmergencyHealth)
        || (settings.FollowingLeader && leader != null && leader.Distance > settings.ActiveFollow.MaxLeaderDistance);

    /// <summary>
    /// Keeps the helper still while it meditates, since any step ends the trance. Catching up with the leader, an
    /// enemy in range or a "follow me" still win; the move or war mode they bring ends the trance on the shard.
    /// </summary>
    /// <returns>True when the helper is holding still for its trance this tick.</returns>
    private bool HoldMeditation(PlayerMobile player, SupportAgentSave settings, Mobile? leader, bool canAttack, long now)
    {
        if (!_meditation.IsActive(now) || now < _followOverrideUntil)
            return false;

        if (settings.FollowingLeader && leader != null && leader.Distance > settings.ActiveFollow.MaxLeaderDistance)
            return false;

        if (canAttack && settings.ActiveCombat.Enabled && FindNearestEnemy(player, settings.LeaderSerial, settings.ActiveCombat, now) != null)
            return false;

        StopMoving(player);
        SetWarMode(player, false);
        _currentEnemy = 0;
        return true;
    }

    /// <returns>True when the helper is saving itself this tick.</returns>
    private bool HandleEmergency(
        PlayerMobile player,
        SupportAgentSave settings,
        SupportClassSettings classSettings,
        Mobile? leader,
        long now
    )
    {
        SupportEmergencySettings emergency = settings.Emergency;

        if (!emergency.Enabled)
        {
            _retreating = false;
            return false;
        }

        int health = HealthPercent(player);

        if (!_retreating && health <= emergency.EmergencyHealth)
        {
            _retreating = true;
            EndCombatRetreat(player);
            _currentEnemy = 0;
            StopMoving(player);
            SetWarMode(player, false);
            if (TryUseRole(classSettings, SupportRole.Emergency, player, leader, null, now))
                return true;

            _status.Show(TazLang.Get("supportagent_status_emergency"), SupportStatus.HUE_DANGER);
        }

        if (!_retreating)
            return false;

        if (health >= Math.Max(emergency.RecoveryHealth, emergency.EmergencyHealth + 1))
        {
            _retreating = false;
            _status.Show(TazLang.Get("supportagent_status_recovered"), SupportStatus.HUE_GOOD);
            return false;
        }

        // Hiding requires peace even if the player entered war mode manually.
        SetWarMode(player, false, forcePeace: HasEnabledAbility(classSettings, SupportRole.Hide));
        if (now < _castUntil)
            return true;

        if (player.IsPoisoned && TryUseRole(classSettings, SupportRole.Cure, player, leader, player, now))
            return true;

        if (TryUseRole(classSettings, SupportRole.LowHealth, player, leader, player, now)
            || TryUseRole(classSettings, SupportRole.Heal, player, leader, player, now)
            || HideWhileRetreating(player, settings, classSettings, leader, now))
            return true;

        SupportCombatSettings combat = settings.ActiveCombat;
        if (FindNearestEnemy(player, settings.LeaderSerial, combat, now) is { } threat && threat.Distance <= combat.MeleeDangerRange)
            MoveAwayFrom(player, threat, leader, settings, combat.PreferredMinRange, now);
        return true;
    }

    /// <summary>
    /// For a helper with an enabled Hide ability: gets clear of enemies, hides and then stays put, since any step
    /// reveals it. It still comes after a leader who walked out of reach, giving up the hiding place.
    /// </summary>
    /// <returns>True when hiding decided this tick.</returns>
    private bool HideWhileRetreating(
        PlayerMobile player,
        SupportAgentSave settings,
        SupportClassSettings classSettings,
        Mobile? leader,
        long now
    )
    {
        if (!HasEnabledAbility(classSettings, SupportRole.Hide))
            return false;

        if (player.IsHidden)
        {
            if (settings.FollowingLeader && leader != null && leader.Distance > settings.ActiveFollow.MaxLeaderDistance)
                FollowLeader(player, leader, settings);
            else
                StopMoving(player);
            return true;
        }

        // The shard refuses to hide while a hostile is this close, so get clear first.
        SupportCombatSettings combat = settings.ActiveCombat;
        var (clearRange, fallbackRange) = SupportHiding.RetreatRanges(player.Skills[SupportHiding.SKILL_ID].Value, combat);
        Mobile? threat = FindNearestEnemy(player, settings.LeaderSerial, combat, now, fallbackRange);
        // TryUseRole stops walking when the skill actually starts. Keep escaping during cooldowns.
        if ((threat == null || threat.Distance > clearRange)
            && TryUseRole(classSettings, SupportRole.Hide, player, leader, null, now))
            return true;

        if (threat != null && threat.Distance < fallbackRange)
            MoveAwayFrom(player, threat, leader, settings, fallbackRange, now);
        return true;
    }

    private static bool HasEnabledAbility(SupportClassSettings classSettings, SupportRole role)
    {
        foreach (SupportAbility ability in classSettings.Abilities)
        {
            if (ability.Enabled && ability.Role == role)
                return true;
        }

        return false;
    }

    /// <returns>True when a command used up this tick.</returns>
    private bool HandleCommands(
        PlayerMobile player,
        SupportAgentSave settings,
        SupportClassSettings classSettings,
        Mobile? leader,
        long now
    )
    {
        if (_followRequested)
        {
            _followRequested = false;
            _currentEnemy = 0;
            _lastAttack = 0;
            SetWarMode(player, false);
            _followOverrideUntil = now + settings.Commands.FollowOverrideMs;
            GameActions.Say(TazLang.Get(!settings.ActiveFollow.Enabled ? "supportagent_follow_disabled"
                : leader == null ? "supportagent_status_noleader" : "supportagent_status_following"));
        }

        if (_blessRequested && now >= _abilityReadyAt)
        {
            _blessRequested = false;

            long remaining = BlessCooldownRemaining(classSettings, now);

            if (remaining > 0)
                GameActions.Say(TazLang.Get("supportagent_status_blesscooldown", [FormatDuration(remaining)]));
            else if (TryUseRole(classSettings, SupportRole.Bless, player, leader, leader ?? player, now))
            {
                GameActions.Say(TazLang.Get("supportagent_blessing_now"));
                return true;
            }
            else if (HasEnabledAbility(classSettings, SupportRole.Bless))
                GameActions.Say(TazLang.Get("supportagent_bless_unavailable"));
        }

        if (!_healRequested)
            return false;

        // Still recovering from the last ability: keep the request and heal as soon as possible.
        if (now < _abilityReadyAt)
            return false;

        _healRequested = false;

        // Same reach as automatic heals: a heal cast from farther away fails and wastes the mana.
        if (leader == null || leader.Distance > settings.HealRange)
        {
            if (HasEnabledAbility(classSettings, SupportRole.Heal))
                GameActions.Say(TazLang.Get("supportagent_status_healtoofar"));
            return false;
        }

        _currentEnemy = 0;
        _lastAttack = 0;
        SetWarMode(player, false);

        // The leader asked, so heal them whatever their health.
        if (TryUseRole(classSettings, SupportRole.Heal, player, leader, leader, now))
        {
            GameActions.Say(TazLang.Get("supportagent_status_healingyou"));
            _followOverrideUntil = now + settings.Commands.FollowOverrideMs;
            return true;
        }

        if (HasEnabledAbility(classSettings, SupportRole.Heal))
            GameActions.Say(TazLang.Get("supportagent_heal_unavailable"));
        return false;
    }

    /// <summary>
    /// Cures poisoned group members. One who is also badly hurt gets a heal first: strong poison can resist the cure
    /// several times, and the patient keeps losing health meanwhile.
    /// </summary>
    private void MaintainOwnHealth(PlayerMobile player, SupportAgentSave settings, SupportClassSettings classSettings, long now)
    {
        if (TryCureMember(player, classSettings, null, player, now)
            || TryUseRole(classSettings, SupportRole.LowHealth, player, null, player, now))
            return;

        if (HealthPercent(player) < settings.HealThreshold)
            TryUseRole(classSettings, SupportRole.Heal, player, null, player, now);
    }

    private bool TryCure(PlayerMobile player, SupportClassSettings classSettings, Mobile? leader, long now)
    {
        foreach (Mobile member in _group)
            if (TryCureMember(player, classSettings, leader, member, now))
                return true;

        return false;
    }

    private bool TryCureMember(PlayerMobile player, SupportClassSettings classSettings, Mobile? leader, Mobile member, long now)
    {
        if (!member.IsPoisoned)
            return false;

        if (HealthPercent(member) < POISONED_HEAL_FIRST_PERCENT
            && TryUseRole(classSettings, SupportRole.Heal, player, leader, member, now))
            return true;

        return TryUseRole(classSettings, SupportRole.Cure, player, leader, member, now);
    }

    /// <summary>Heals the group member in most need below the heal threshold; see <see cref="HealNeed" />.</summary>
    private bool TryHeal(
        PlayerMobile player,
        SupportAgentSave settings,
        SupportClassSettings classSettings,
        Mobile? leader,
        long now
    )
    {
        _group.Sort(_healOrder);

        foreach (Mobile member in _group)
        {
            if (HealthPercent(member) < settings.HealThreshold
                && TryUseRole(classSettings, SupportRole.Heal, player, leader, member, now))
                return true;
        }

        return false;
    }

    /// <summary>Health % used to order patients: lower is more urgent. The helper and leader count as worse off.</summary>
    private int HealNeed(Mobile member)
    {
        bool priority = member == _world.Player || member.Serial == Settings.LeaderSerial;
        return HealthPercent(member) - (priority ? PRIORITY_HEAL_BONUS : 0);
    }

    private int CompareHealNeed(Mobile left, Mobile right) => HealNeed(left).CompareTo(HealNeed(right));

    private bool TryBuff(PlayerMobile player, SupportClassSettings classSettings, Mobile? leader, long now) =>
        TryUseRole(classSettings, SupportRole.Buff, player, leader, null, now);

    /// <summary>Shortest cooldown left among enabled bless abilities; 0 when one is ready.</summary>
    private long BlessCooldownRemaining(SupportClassSettings classSettings, long now)
    {
        long shortest = long.MaxValue;

        foreach (SupportAbility ability in classSettings.Abilities)
        {
            if (ability.Enabled && ability.Role == SupportRole.Bless)
                shortest = Math.Min(shortest, _runner.RemainingCooldownMs(ability, now));
        }

        return shortest == long.MaxValue ? 0 : shortest;
    }

    private static string FormatDuration(long ms)
    {
        var time = TimeSpan.FromMilliseconds(ms);
        return time.TotalMinutes >= 1 ? $"{(int)time.TotalMinutes}m {time.Seconds}s" : $"{Math.Max(1, time.Seconds)}s";
    }

    /// <summary>
    /// Uses the first enabled, ready ability of <paramref name="role" /> that has a valid target. Waits for the
    /// previous ability's recovery, except in an emergency.
    /// </summary>
    private bool TryUseRole(
        SupportClassSettings classSettings,
        SupportRole role,
        PlayerMobile player,
        Mobile? leader,
        Mobile? patient,
        long now
    )
    {
        if (!SupportClassPresets.CanUseRole(classSettings.Class, role)
            || now < _castUntil || _runner.IsWaiting || player.IsCasting || _world.TargetManager.IsTargeting
            || TargetManager.NextAutoTarget.IsSet || ShardSpellCaster.Instance.IsCasting
            || BandageManager.Instance.IsBandaging || IsWaitingForAnotherHeal || IsWaitingForPetCursor
            || (_chestPicker.IsWaitingForCursor
                && !(classSettings.Class == SupportClass.Thief && role is SupportRole.LowHealth or SupportRole.Hide))
            || Client.Game.UO.GameCursor.ItemHold.Enabled
            || (role != SupportRole.Emergency && now < _abilityReadyAt))
            return false;

        bool waitingForSkinCursor = AutoSkinningManager.Instance.IsWaitingForCursor;
        // An earlier ability that is only cooling down (a potion between drinks) is still the better choice.
        bool earlierCoolingDown = false;
        foreach (SupportAbility ability in classSettings.Abilities)
        {
            if (!ability.Enabled || ability.Role != role || !IsBelowThreshold(ability, player))
                continue;

            // Direct bandage packets do not open a cursor, so a needed heal can still proceed.
            if (waitingForSkinCursor && (ability.Action != SupportActionType.Bandage
                || GameActions.UsesBandageTargetCursor(ProfileManager.CurrentProfile, Client.Game.UO.Version)))
                continue;

            if (ability.Action == SupportActionType.Meditate && (earlierCoolingDown || !CanStartMeditation(player, now)))
                continue;

            if (!_runner.IsOffCooldown(ability, now))
            {
                earlierCoolingDown = true;
                continue;
            }

            // Checked after the cooldown so the mobile scan only runs when the attack is ready.
            if (ability.Role == SupportRole.AreaAttack && !HasHostileWithin(player, ability.Range, now))
                continue;

            // Still active according to the shard's buff icon: casting again would waste the turn.
            if (ability.ActiveBuff is { } buff && player.IsBuffIconExists(buff))
                continue;

            if (!_runner.HasRequirements(ability))
            {
                ReportMissing(ability);
                continue;
            }

            if (!TryResolveTarget(ability, player, leader, patient, out uint target))
                continue;

            // Casting while walking gets interrupted, so stand still first.
            if (ability.CastTimeMs > 0)
                StopMoving(player);

            if (_runner.TryUse(ability, target, now, started => StartAbility(ability, patient, started)))
            {
                if (ability.Action is not (SupportActionType.CastSpell or SupportActionType.CastShardSpell))
                    StartAbility(ability, patient, now);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a trance could start and last: none running, the shard's wait is over and no enemy is close enough
    /// to pull the helper into a fight straight away.
    /// </summary>
    private bool CanStartMeditation(PlayerMobile player, long now)
    {
        if (!_meditation.CanStart(now))
            return false;

        SupportAgentSave settings = Settings;
        return !SupportClassPresets.CanAttack(settings.Class) || !settings.ActiveCombat.Enabled
            || FindNearestEnemy(player, settings.LeaderSerial, settings.ActiveCombat, now) == null;
    }

    /// <summary>Drinks a potion when one of the helper's own bars is low: health, then mana, then stamina.</summary>
    private bool TryRefresh(PlayerMobile player, SupportClassSettings classSettings, Mobile? leader, long now) =>
        TryUseRole(classSettings, SupportRole.LowHealth, player, leader, player, now)
        || TryUseRole(classSettings, SupportRole.LowMana, player, leader, player, now)
        || TryUseRole(classSettings, SupportRole.LowStamina, player, leader, player, now);

    /// <summary>
    /// Low-bar abilities wait until their bar reaches the ability's %; every other role always qualifies. While the
    /// helper saves itself, health abilities keep going up to the recovery %, so it doesn't sit hurt in between.
    /// </summary>
    private bool IsBelowThreshold(SupportAbility ability, PlayerMobile player) => ability.Role switch
    {
        SupportRole.LowHealth => HealthPercent(player) <= (_retreating
            ? Math.Max(ability.ThresholdPercent, Settings.Emergency.RecoveryHealth - 1)
            : ability.ThresholdPercent),
        SupportRole.LowMana => Percent(player.Mana, player.ManaMax) <= ability.ThresholdPercent,
        SupportRole.LowStamina => Percent(player.Stamina, player.StaminaMax) <= ability.ThresholdPercent,
        _ => true
    };

    private static int Percent(ushort value, ushort max) => max == 0 ? 100 : value * 100 / max;

    private void StartAbility(SupportAbility ability, Mobile? patient, long now)
    {
        _castUntil = now + (ability.Action == SupportActionType.Bandage
            ? Math.Max(ability.CastTimeMs, ability.CooldownMs) : ability.CastTimeMs);
        _abilityReadyAt = _castUntil + ability.RecoveryMs;
        _attackRequest.OnAbilityStarted(ability, _abilityReadyAt);
        ShowAbilityStatus(ability, patient);
    }

    private static bool TryResolveTarget(
        SupportAbility ability,
        PlayerMobile player,
        Mobile? leader,
        Mobile? patient,
        out uint target
    )
    {
        SupportTargetMode targetMode = SupportClassPresets.EffectiveTarget(ability);
        if (SupportClassPresets.IsAngelicAura(ability))
        {
            target = 0;
            return patient == null || patient == player || player.World.Party.Contains(patient.Serial);
        }

        Mobile? mobile = targetMode switch
        {
            SupportTargetMode.Self => player,
            SupportTargetMode.Leader => leader,
            SupportTargetMode.Patient => patient ?? player,
            _ => null
        };

        target = mobile?.Serial ?? 0;

        if (targetMode == SupportTargetMode.None)
            return true;

        if (mobile == null || mobile.IsDead || mobile.IsDestroyed)
            return false;

        return ability.Action != SupportActionType.Bandage || mobile.Distance <= BANDAGE_RANGE;
    }

    /// <summary>Fills <see cref="_group" /> with the helper, the leader and nearby living friends.</summary>
    private void BuildGroup(PlayerMobile player, Mobile? leader, SupportAgentSave settings)
    {
        _group.Clear();
        _group.Add(player);

        if (leader != null && !leader.IsDead && leader.Distance <= settings.HealRange)
            _group.Add(leader);

        if (!settings.HealFriends)
            return;

        foreach (uint serial in FriendsListManager.Instance.GetAllFriends())
        {
            if (serial == player.Serial || serial == settings.LeaderSerial)
                continue;

            Mobile? friend = _world.Mobiles.Get(serial);

            if (friend is { IsDestroyed: false, IsDead: false } && friend.HitsMax > 0 && friend.Distance <= settings.HealRange)
                _group.Add(friend);
        }
    }

    /// <returns>True while an enemy is being fought or avoided.</returns>
    private bool Fight(PlayerMobile player, Mobile? leader, SupportAgentSave settings, long now)
    {
        SupportCombatSettings combat = settings.ActiveCombat;
        Mobile? enemy = _currentEnemy != 0 ? _world.Mobiles.Get(_currentEnemy) : null;

        if (enemy == null || IsIgnored(enemy.Serial, now) || !IsValidEnemy(enemy, player, settings.LeaderSerial, combat))
            enemy = FindNearestEnemy(player, settings.LeaderSerial, combat, now);

        uint previousEnemy = _currentEnemy;
        _currentEnemy = enemy?.Serial ?? 0;

        if (enemy == null)
        {
            // Finish backing off even if a step carries the helper beyond attack range.
            if (combat.KeepDistance && _backingOff)
                KeepDistance(player, leader, settings, now);
            return combat.KeepDistance && _backingOff;
        }

        if (enemy.Serial != previousEnemy)
            _status.Show(TazLang.Get("supportagent_status_attacking", [MobileName(enemy)]), SupportStatus.HUE_COMBAT);

        if (settings.Class == SupportClass.Ranger && settings.RangerPetEnabled)
            OrderPetAttack(player, enemy, now);

        // War mode stays on while backing off, so the helper shoots as soon as it stops.
        if (combat.KeepDistance)
            KeepDistance(player, leader, settings, now);
        else
            EndCombatRetreat(player);

        return Attack(player, enemy, combat, now);
    }

    /// <summary>
    /// Backs away from an enemy that got too close, unless it keeps catching up: then the helper holds its ground
    /// for a while, because a ranged fighter that only ever retreats never gets a shot off.
    /// </summary>
    private void KeepDistance(PlayerMobile player, Mobile? leader, SupportAgentSave settings, long now)
    {
        SupportCombatSettings combat = settings.ActiveCombat;
        int range = Math.Max(combat.MeleeDangerRange + 1, combat.PreferredMinRange);
        Mobile? threat = FindNearestEnemy(player, settings.LeaderSerial, combat, now,
            dangerRange: _backingOff ? range - 1 : combat.MeleeDangerRange);

        if (threat == null)
        {
            EndCombatRetreat(player);
            return;
        }

        if (now < _holdGroundUntil)
            return;

        if (!_backingOff)
        {
            _backingOff = true;
            if (now - _backOffWindowStart > KITE_WINDOW_MS)
            {
                _backOffWindowStart = now;
                _backOffCount = 0;
            }

            if (++_backOffCount >= KITE_LIMIT)
            {
                _backOffCount = 0;
                _holdGroundUntil = now + HOLD_GROUND_MS;
                EndCombatRetreat(player);
                _status.Show(TazLang.Get("supportagent_status_holdground"), SupportStatus.HUE_COMBAT);
                return;
            }
        }

        _status.Show(TazLang.Get("supportagent_status_backingoff"), SupportStatus.HUE_COMBAT);
        MoveAwayFrom(player, threat, leader, settings, range, now, combatRetreat: true);
    }

    private void EndCombatRetreat(PlayerMobile player)
    {
        if (_combatRetreatDestination is Point destination && player.Pathfinder.AutoWalking
            && player.Pathfinder.EndPoint == destination)
            player.Pathfinder.StopAutoWalk();

        _combatRetreatDestination = null;
        _backingOff = false;
    }

    /// <summary>
    /// Sends the attack and resends it until the server confirms. An enemy that never confirms is skipped for
    /// <see cref="IGNORE_ENEMY_MS" />, so the helper doesn't stand idle in front of something it can't hit.
    /// </summary>
    /// <returns>False when the enemy was just given up on.</returns>
    private bool Attack(PlayerMobile player, Mobile enemy, SupportCombatSettings combat, long now)
    {
        // War mode stays on for the whole fight; a no-op once it is on.
        SetWarMode(player, true);

        // A confirmation only counts for an attack sent in this request and while still in war mode: the
        // client's confirmed target outlives a pause in the fight (catching up, an emergency), and trusting it
        // would leave the helper idle with war mode off.
        if (now < _attackRequest.ReadyAt)
            return true;

        if (_weaponSwitch.ShouldSwitch(enemy.Serial, Settings.GetClassSettings(Settings.Class).SwitchWeaponOnTargetChange)
            && Scenes.GameScene.Instance?.WeaponSwitch.TryStartForSupport(_world, enemy.Serial) == true)
            _weaponSwitch.MarkHandled();

        bool newRequest = _attackRequest.Target != enemy.Serial;
        bool confirmed = !newRequest && player.InWarMode && _world.TargetManager.ConfirmedAttack == enemy.Serial;

        // A new enemy, or a confirmed attack that was since dropped, starts a fresh set of tries.
        if (newRequest || (_attackConfirmed && !confirmed))
        {
            _attackRequest = new SupportAttackRequest(enemy.Serial);
            _attackAttempts = 0;
        }

        _attackConfirmed = confirmed;

        if (confirmed)
            return true;

        bool retryDue = _attackAttempts == 0 || now - _lastAttack >= Math.Max(1000, combat.AttackIntervalMs);

        if (!retryDue)
            return true;

        if (_attackAttempts >= MAX_ATTACK_ATTEMPTS)
        {
            Log.Debug($"Support Agent gave up on 0x{enemy.Serial:X8}: attack never confirmed.");
            _ignoredEnemies[enemy.Serial] = now + IGNORE_ENEMY_MS;
            _currentEnemy = 0;
            _attackRequest = default;
            return false;
        }

        if (_attackAttempts == 0)
            _world.TargetManager.ConfirmedAttack = 0;
        GameActions.Attack(_world, enemy.Serial);
        Log.Debug($"Support Agent attack: 0x{enemy.Serial:X8}, attempt {_attackAttempts + 1}.");
        _attackAttempts++;
        _lastAttack = now;
        return true;
    }

    /// <summary>Whether <paramref name="serial" /> is being skipped; forgets it once its time is up.</summary>
    private bool IsIgnored(uint serial, long now)
    {
        if (!_ignoredEnemies.TryGetValue(serial, out long until))
            return false;

        if (now < until)
            return true;

        _ignoredEnemies.Remove(serial);
        return false;
    }

    private void OrderPetAttack(PlayerMobile player, Mobile enemy, long now)
    {
        if (_world.TargetManager.IsTargeting || TargetManager.NextAutoTarget.IsSet || AutoSkinningManager.Instance.IsWaitingForCursor
            || player.IsCasting || ShardSpellCaster.Instance.IsCasting || BandageManager.Instance.IsBandaging
            || IsWaitingForAnotherHeal
            || Client.Game.UO.GameCursor.ItemHold.Enabled || enemy.Serial == Settings.RangerPetSerial
            || RangerPet is not { } pet || string.IsNullOrWhiteSpace(pet.Name)
            || !_petOrder.TryBegin(pet.Serial, enemy.Serial, now))
            return;

        GameActions.Say($"{pet.Name.Trim()} kill");
    }

    private bool IsWaitingForAnotherHeal => BandageManager.Instance.IsWaitingForHealingSpellCursor
        || SelfHealManager.IsWaitingForCursor || _world.Party.HasPendingHealCursor;

    private Mobile? FindNearestEnemy(PlayerMobile player, uint leaderSerial, SupportCombatSettings combat, long now, int? dangerRange = null)
    {
        Mobile? nearest = null;
        int nearestDistance = int.MaxValue;

        foreach (Mobile mobile in _world.Mobiles.Values)
        {
            // Failed attacks and short attack ranges do not make a monster safe.
            if (dangerRange is int range
                ? mobile.Distance > range || !IsThreat(mobile, player, leaderSerial)
                : !IsValidEnemy(mobile, player, leaderSerial, combat) || IsIgnored(mobile.Serial, now))
                continue;

            int distance = mobile.Distance;

            if (distance < nearestDistance)
            {
                nearest = mobile;
                nearestDistance = distance;
            }
        }

        return nearest;
    }

    /// <summary>Whether any enemy the helper would fight is within <paramref name="range" /> tiles.</summary>
    private bool HasHostileWithin(PlayerMobile player, int range, long now)
    {
        SupportAgentSave settings = Settings;

        foreach (Mobile mobile in _world.Mobiles.Values)
        {
            if (mobile.Distance <= range && !IsIgnored(mobile.Serial, now)
                && IsHostile(mobile, player, settings.LeaderSerial, settings.ActiveCombat))
                return true;
        }

        return false;
    }

    /// <summary>A hostile (see <see cref="IsHostile" />) within the attack range.</summary>
    private static bool IsValidEnemy(Mobile mobile, PlayerMobile player, uint leaderSerial, SupportCombatSettings combat) =>
        mobile.Distance <= combat.AttackRange && IsHostile(mobile, player, leaderSerial, combat);

    /// <summary>An eligible monster whose notoriety is enabled in the helper's combat settings.</summary>
    internal static bool IsHostile(Mobile mobile, PlayerMobile player, uint leaderSerial, SupportCombatSettings combat) =>
        CanAttackNotoriety(mobile.NotorietyFlag, combat) && IsThreat(mobile, player, leaderSerial);

    internal static bool CanAttackNotoriety(NotorietyFlag notoriety, SupportCombatSettings combat) => notoriety switch
    {
        NotorietyFlag.Gray => combat.AttackGray,
        NotorietyFlag.Enemy or NotorietyFlag.Murderer => combat.AttackRed,
        _ => false
    };

    internal static bool IsThreat(Mobile mobile, PlayerMobile player, uint leaderSerial) =>
        mobile.NotorietyFlag is NotorietyFlag.Gray or NotorietyFlag.Murderer or NotorietyFlag.Enemy
        && !mobile.IsDestroyed && !mobile.IsDead && !mobile.IsRenamable && !mobile.IsHuman
        && mobile != player && mobile.Serial != leaderSerial && !FriendsListManager.Instance.IsFriend(mobile.Serial);

    /// <summary>
    /// Walks away from <paramref name="enemy" /> until about <paramref name="range" /> tiles apart, in the direction
    /// that keeps the helper within reach of the leader. Without that, a retreat could cross the catch-up distance
    /// and send the helper straight back past the enemy.
    /// </summary>
    private void MoveAwayFrom(
        PlayerMobile player,
        Mobile enemy,
        Mobile? leader,
        SupportAgentSave settings,
        int range,
        long now,
        bool combatRetreat = false
    )
    {
        if (now < _nextRetreatPath || (player.Pathfinder.AutoWalking && _retreatEnemy == enemy.Serial
            && (!combatRetreat || player.Pathfinder.EndPoint == _combatRetreatDestination)
            && Math.Max(Math.Abs(enemy.X - _retreatX), Math.Abs(enemy.Y - _retreatY)) <= FOLLOW_REPATH_TILES))
            return;

        _nextRetreatPath = now + RETREAT_REPATH_MS;
        _retreatEnemy = enemy.Serial;
        _retreatX = enemy.X;
        _retreatY = enemy.Y;

        bool stayNearLeader = settings.ActiveFollow.Enabled && leader != null;
        RetreatPlan plan = new()
        {
            PlayerX = player.X,
            PlayerY = player.Y,
            EnemyX = enemy.X,
            EnemyY = enemy.Y,
            HasLeader = stayNearLeader,
            LeaderX = stayNearLeader ? leader!.X : 0,
            LeaderY = stayNearLeader ? leader!.Y : 0,
            // One tile inside the catch-up distance, so the retreat itself never triggers a catch-up.
            LeaderLimit = Math.Max(1, settings.ActiveFollow.MaxLeaderDistance - 1),
            Step = Math.Max(combatRetreat ? 1 : MIN_RETREAT_STEP, range - enemy.Distance)
        };

        int tried = 0;

        for (int attempt = 0; attempt < MAX_RETREAT_TRIES; attempt++)
        {
            int direction = PickRetreatDirection(plan, tried);

            if (direction < 0)
                return;

            tried |= 1 << direction;
            int targetX = player.X + DIRECTION_X[direction] * plan.Step;
            int targetY = player.Y + DIRECTION_Y[direction] * plan.Step;

            // A one-tile path with tolerance 1 can complete without taking a step.
            if (player.Pathfinder.WalkTo(targetX, targetY, player.Z, combatRetreat ? 0 : 1))
            {
                if (combatRetreat)
                    _combatRetreatDestination = player.Pathfinder.EndPoint;

                Log.Debug("Support Agent started a retreat path.");
                return;
            }
        }
    }

    /// <summary>
    /// Best untried compass direction that gains distance from the enemy without stepping toward it. Directions that
    /// stay within the leader limit win: the farthest from the enemy, then the straightest away, then the nearest to
    /// the leader. Failing that, the one nearest to the leader.
    /// </summary>
    /// <param name="plan">Where everyone stands and how far to go.</param>
    /// <param name="tried">Bit per direction index already tried and found blocked.</param>
    /// <returns>The direction index (0 = north, clockwise), or -1 when no direction gains distance (cornered).</returns>
    internal static int PickRetreatDirection(in RetreatPlan plan, int tried)
    {
        int awayX = plan.PlayerX - plan.EnemyX;
        int awayY = plan.PlayerY - plan.EnemyY;
        int currentEnemyDistance = TileDistance(plan.PlayerX, plan.PlayerY, plan.EnemyX, plan.EnemyY);
        int best = -1;
        int bestRank = -1;

        for (int direction = 0; direction < DIRECTION_X.Length; direction++)
        {
            if ((tried & (1 << direction)) != 0)
                continue;

            // Any component toward the enemy would walk past it, even when the end point is farther away.
            int alignment = DIRECTION_X[direction] * Math.Sign(awayX) + DIRECTION_Y[direction] * Math.Sign(awayY);
            if (alignment < 0 && (awayX != 0 || awayY != 0))
                continue;

            int x = plan.PlayerX + DIRECTION_X[direction] * plan.Step;
            int y = plan.PlayerY + DIRECTION_Y[direction] * plan.Step;
            int enemyDistance = TileDistance(x, y, plan.EnemyX, plan.EnemyY);

            if (enemyDistance <= currentEnemyDistance)
                continue;

            int leaderDistance = plan.HasLeader ? TileDistance(x, y, plan.LeaderX, plan.LeaderY) : 0;
            int rank = RetreatRank(direction, alignment, enemyDistance, leaderDistance, leaderDistance <= plan.LeaderLimit);

            if (rank > bestRank)
            {
                best = direction;
                bestRank = rank;
            }
        }

        return best;
    }

    /// <summary>
    /// Orders retreat options as one number, higher is better; see <see cref="PickRetreatDirection" /> for the order.
    /// Straightness favours a straight step over a diagonal one with the same alignment.
    /// </summary>
    private static int RetreatRank(int direction, int alignment, int enemyDistance, int leaderDistance, bool inReach)
    {
        bool diagonal = DIRECTION_X[direction] != 0 && DIRECTION_Y[direction] != 0;
        int straightness = Math.Max(0, alignment) * Math.Max(0, alignment) * (diagonal ? 1 : 2);
        int enemyScore = Math.Min(enemyDistance, 99);
        int leaderScore = 999 - Math.Min(leaderDistance, 999);

        return inReach
            ? 1_000_000 + enemyScore * 10_000 + straightness * 1_000 + leaderScore
            : leaderScore * 1_000 + enemyScore * 10 + straightness;
    }

    /// <summary>UO tile distance: the larger of the two axis gaps.</summary>
    private static int TileDistance(int x1, int y1, int x2, int y2) => Math.Max(Math.Abs(x1 - x2), Math.Abs(y1 - y2));

    /// <summary>
    /// Walks toward the leader. A walk already under way is redirected once the leader has moved on from where it
    /// was heading, instead of finishing at the leader's old spot first.
    /// </summary>
    private void FollowLeader(PlayerMobile player, Mobile leader, SupportAgentSave settings)
    {
        SupportFollowSettings follow = settings.ActiveFollow;
        if (!follow.Enabled)
            return;

        if (player.Pathfinder.AutoWalking)
        {
            int moved = Math.Max(Math.Abs(leader.X - _followTargetX), Math.Abs(leader.Y - _followTargetY));

            if (moved <= FOLLOW_REPATH_TILES)
                return;

            player.Pathfinder.StopAutoWalk();
        }

        if (leader.Distance <= follow.FollowDistance || Time.Ticks < _nextFollowPath)
            return;

        _nextFollowPath = Time.Ticks + 500;
        if (player.Pathfinder.WalkTo(leader.X, leader.Y, leader.Z, follow.FollowDistance))
        {
            _followTargetX = leader.X;
            _followTargetY = leader.Y;
            Log.Debug("Support Agent started a follow path.");
        }
    }

    private static void StopMoving(PlayerMobile player)
    {
        if (player.Pathfinder.AutoWalking)
            player.Pathfinder.StopAutoWalk();
    }

    /// <summary>Changes war mode only when needed, and preserves manual war mode except for emergency hiding.</summary>
    private void SetWarMode(PlayerMobile player, bool enabled, bool forcePeace = false)
    {
        if (!enabled)
            _attackRequest = default;

        if (Time.Ticks < _warModeRetryAt)
            return;

        if (enabled)
        {
            if (!player.InWarMode)
            {
                GameActions.RequestWarMode(player, true);
                _warModeRetryAt = Time.Ticks + 750;
                _warModeByAgent = true;
            }

            return;
        }

        if ((_warModeByAgent || forcePeace) && player.InWarMode)
        {
            GameActions.RequestWarMode(player, false);
            _warModeRetryAt = Time.Ticks + 750;
        }

        _warModeByAgent = false;
    }

    private void Stop(PlayerMobile player)
    {
        _chestPicker.Reset(player);
        _weaponSwitch = default;
        StopMoving(player);
        SetWarMode(player, false);
        _runner.Reset();
        _petOrder.Reset();
        _currentEnemy = 0;
        _retreating = false;
        _followRequested = false;
        _followOverrideUntil = 0;
        _healRequested = false;
        _blessRequested = false;
        _ignoredEnemies.Clear();
        _meditation.Reset();
        _backingOff = false;
        _combatRetreatDestination = null;
        _backOffCount = 0;
        _holdGroundUntil = 0;
        _castUntil = 0;
        _abilityReadyAt = 0;
        _wasEnabled = false;
    }

    /// <summary>Says above the helper's head what an ability it just started is for.</summary>
    private void ShowAbilityStatus(SupportAbility ability, Mobile? patient)
    {
        PlayerMobile? player = _world.Player;
        Mobile? subject = patient ?? player;
        string name = subject == null ? "" : MobileName(subject);
        int health = subject == null ? 100 : HealthPercent(subject);

        switch (ability.Role)
        {
            case SupportRole.Heal when SupportClassPresets.EffectiveTarget(ability) == SupportTargetMode.None:
                _status.Show(TazLang.Get("supportagent_status_areaheal", [ability.DisplayName, name, health.ToString()]), SupportStatus.HUE_GOOD);
                break;
            case SupportRole.Heal:
                _status.Show(TazLang.Get("supportagent_status_healing", [name, health.ToString()]), SupportStatus.HUE_GOOD);
                break;
            case SupportRole.Cure:
                _status.Show(TazLang.Get("supportagent_status_curing", [name]), SupportStatus.HUE_GOOD);
                break;
            case SupportRole.Buff:
                _status.Show(ability.DisplayName, SupportStatus.HUE_BUFF);
                break;
            case SupportRole.Emergency:
                _status.Show(TazLang.Get("supportagent_status_emergencyability", [ability.DisplayName]), SupportStatus.HUE_DANGER);
                break;
            case SupportRole.Bless:
                _status.Show(TazLang.Get("supportagent_status_blessing", [name]), SupportStatus.HUE_BUFF);
                break;
            case SupportRole.Hide:
                _status.Show(TazLang.Get("supportagent_status_hiding"), SupportStatus.HUE_BUFF);
                break;
            case SupportRole.AreaAttack when ability.Id == "thief.shuriken":
                GameActions.Say(TazLang.Get("supportagent_status_shuriken"));
                break;
            case SupportRole.AreaAttack:
                _status.Show(ability.DisplayName, SupportStatus.HUE_COMBAT);
                break;
            case SupportRole.LowHealth:
                _status.Show(ability.DisplayName, SupportStatus.HUE_GOOD);
                break;
            case SupportRole.LowMana when ability.Action == SupportActionType.Meditate:
                _status.Show(TazLang.Get("supportagent_status_meditating"), SupportStatus.HUE_BUFF);
                break;
            case SupportRole.LowMana:
            case SupportRole.LowStamina:
                _status.Show(ability.DisplayName, SupportStatus.HUE_BUFF);
                break;
        }
    }

    /// <summary>Explains why a needed ability can't be used: no item picked, or out of bandages.</summary>
    private void ReportMissing(SupportAbility ability)
    {
        switch (ability.Action)
        {
            // An item looked up by graphic (a potion) is used up, not unpicked.
            case SupportActionType.UseItem when ability.ItemGraphic != 0:
                _status.Problem("item:" + ability.Id, TazLang.Get("supportagent_status_outof", [ability.DisplayName]));
                break;
            case SupportActionType.UseItem:
            case SupportActionType.UseItemAndGumpButton:
                _status.Problem("item:" + ability.Id, TazLang.Get("supportagent_status_noitem", [ability.DisplayName]));
                break;
            case SupportActionType.Bandage:
                _status.Problem("bandages", TazLang.Get("supportagent_status_nobandages"));
                break;
            case SupportActionType.CastShardSpell when ShardSpellCaster.Instance.GetBookSerial(ability.ShardBook) == 0:
                _status.Problem("book:" + ability.ShardBook, TazLang.Get("supportagent_status_nobook", [ShardSpellCatalog.Get(ability.ShardBook).Name]));
                break;
        }
    }

    private static SupportAgentSave LoadSettings()
    {
        SupportAgentSave settings = SupportAgentSave.Load();
        settings.AddNewPresetAbilities();
        uint legacySongbook = SupportClassPresets.ConvertLegacyBardSong(settings, out int oldButton);
        if (SerialHelper.IsItem(legacySongbook) && ShardSpellCaster.Instance.GetBookSerial(ShardSpellBook.Songs) == 0)
        {
            if (oldButton > 0 && oldButton != ShardSpellCaster.Instance.GetButton(ShardSpellBook.Songs, SupportClassPresets.SONG_OF_LIFE_INDEX))
                ShardSpellCaster.Instance.SetButton(ShardSpellBook.Songs, SupportClassPresets.SONG_OF_LIFE_INDEX, oldButton);
            ShardSpellCaster.Instance.SetBookSerial(ShardSpellBook.Songs, legacySongbook);
        }
        return settings;
    }

    private static string MobileName(Mobile mobile) => string.IsNullOrEmpty(mobile.Name) ? "?" : mobile.Name;

    private static int HealthPercent(Mobile mobile) =>
        mobile.HitsMax == 0 ? 100 : mobile.Hits * 100 / mobile.HitsMax;

    /// <summary>
    /// Reads the shard's replies to Meditation, which come as system messages with no speaker. Uses the raw event so
    /// a journal filter hiding those lines can't leave the helper thinking it is still meditating.
    /// </summary>
    private void OnRawMessageReceived(object? sender, MessageEventArgs e)
    {
        if (string.IsNullOrEmpty(e.Text) || _settings is not { Enabled: true } settings)
            return;

        if (settings.Class == SupportClass.Thief)
            _chestPicker.OnJournal(e, Time.Ticks);

        if (e.Parent != null)
            return;

        if (_meditation.OnSystemMessage(e.Text, Time.Ticks) is { } refusal)
            _status.Problem("meditate", TazLang.Get("supportagent_status_cantmeditate", [refusal]));
    }

    /// <summary>Handles spoken commands from the selected leader.</summary>
    private void OnMessageReceived(object? sender, MessageEventArgs e)
    {
        SupportAgentSave? settings = _settings;

        if (settings == null || e.Parent == null || string.IsNullOrEmpty(e.Text))
            return;

        string? helperName = _world.Player?.Name;
        bool wasPaused = _pause.Active;
        if (!_pause.AllowOtherCommands(settings, e.Parent.Serial, e.Text, helperName))
        {
            if (wasPaused != _pause.Active && _world.Player is { } player)
            {
                if (_pause.Active)
                {
                    if (_retreating)
                    {
                        // Preserve an emergency already in progress, and stop any movement toward the leader.
                        StopMoving(player);
                        _followRequested = _healRequested = _blessRequested = false;
                        _followOverrideUntil = 0;
                        _chestPicker.Reset(player);
                        _petOrder.Reset();
                    }
                    else
                    {
                        Stop(player);
                    }
                }
                GameActions.Say(TazLang.Get(_pause.Active ? "supportagent_pause_reply" : "supportagent_resumed"));
            }
            return;
        }

        SupportCommandSettings commands = settings.Commands;
        if (IsCommand(e.Text, commands.FollowCommand, helperName))
        {
            _followRequested = true;
            return;
        }

        if (SupportClassPresets.CanUseRole(settings.Class, SupportRole.Bless) && IsCommand(e.Text, commands.BlessCommand, helperName))
            _blessRequested = true;
        else if (SupportClassPresets.CanUseRole(settings.Class, SupportRole.Heal) && IsCommand(e.Text, commands.HealCommand, helperName))
            _healRequested = true;
    }

    /// <summary>
    /// Whether <paramref name="text" /> starts with <paramref name="command" />, optionally addressed by the
    /// helper's name first ("Bob, heal me"). Matching anywhere in the sentence would also fire on pet orders such
    /// as "all follow me", or on "don't heal me".
    /// </summary>
    /// <param name="text">What the leader said.</param>
    /// <param name="command">The configured phrase.</param>
    /// <param name="helperName">This helper's name, accepted as a prefix; null or empty for none.</param>
    /// <returns>True when the sentence is the command.</returns>
    internal static bool IsCommand(string text, string command, string? helperName)
    {
        ReadOnlySpan<char> phrase = command.AsSpan().Trim();

        if (phrase.IsEmpty)
            return false;

        ReadOnlySpan<char> spoken = text.AsSpan().Trim();

        if (!string.IsNullOrWhiteSpace(helperName) && StartsWithWords(spoken, helperName.AsSpan().Trim()))
            spoken = spoken[helperName.Trim().Length..].TrimStart(" ,:".AsSpan());

        return StartsWithWords(spoken, phrase);
    }

    /// <summary>Case-insensitive prefix match that ends on a word boundary, so "heal me" doesn't match "heal meat".</summary>
    private static bool StartsWithWords(ReadOnlySpan<char> text, ReadOnlySpan<char> words) =>
        text.StartsWith(words, StringComparison.OrdinalIgnoreCase)
        && (text.Length == words.Length || !char.IsLetterOrDigit(text[words.Length]));

    #endregion
}

/// <summary>A pause belongs to the current leader and session, never to the saved profile.</summary>
internal sealed class SupportPause
{
    private uint _pausedBy;
    internal bool Active => _pausedBy != 0;

    internal void Refresh(SupportAgentSave settings)
    {
        if (!settings.Enabled || !settings.Commands.Enabled || settings.LeaderSerial != _pausedBy)
            _pausedBy = 0;
    }

    internal bool AllowOtherCommands(SupportAgentSave settings, uint speaker, string text, string? helperName)
    {
        if (!settings.Enabled || !settings.Commands.Enabled || speaker == 0 || speaker != settings.LeaderSerial)
            return false;

        if (SupportAgentManager.IsCommand(text, settings.Commands.ResumeCommand, helperName))
            _pausedBy = 0;
        else if (SupportAgentManager.IsCommand(text, settings.Commands.PauseCommand, helperName))
            _pausedBy = speaker;
        else
            return !Active;

        return false;
    }
}

/// <summary>Tracks target changes independently of attack retries and shuriken recovery.</summary>
internal struct SupportWeaponSwitch
{
    private uint _target;
    private bool _pending;

    internal bool ShouldSwitch(uint target, bool enabled)
    {
        if (_target != target)
        {
            _target = target;
            _pending = enabled;
        }
        if (!enabled)
            _pending = false;
        return _pending;
    }

    internal void MarkHandled() => _pending = false;
}

/// <summary>Only an uninterrupted attack request can use the shard's last confirmation.</summary>
internal struct SupportAttackRequest(uint target)
{
    internal uint Target { get; private set; } = target;
    internal long ReadyAt { get; private set; }

    internal void OnAbilityStarted(SupportAbility ability, long recoveryEnds)
    {
        // Throwing shurikens can stop combat without clearing the shard's confirmed target.
        // Leave enemy selection to Fight so it can check range and safety again after recovery.
        if (ability.Role == SupportRole.AreaAttack)
        {
            Target = 0;
            ReadyAt = recoveryEnds;
        }
    }
}

/// <summary>Tile positions and limits for one retreat-direction choice.</summary>
internal readonly struct RetreatPlan
{
    public int PlayerX { get; init; }
    public int PlayerY { get; init; }
    public int EnemyX { get; init; }
    public int EnemyY { get; init; }

    /// <summary>Whether to stay near the leader; false when following is off or there is no leader.</summary>
    public bool HasLeader { get; init; }

    public int LeaderX { get; init; }
    public int LeaderY { get; init; }

    /// <summary>Farthest the helper may end up from the leader, in tiles.</summary>
    public int LeaderLimit { get; init; }

    /// <summary>Tiles to walk.</summary>
    public int Step { get; init; }
}
