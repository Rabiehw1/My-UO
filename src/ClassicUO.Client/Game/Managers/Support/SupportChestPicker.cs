#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using ClassicUO.Configuration;
using ClassicUO.Game.Data;
using ClassicUO.Game.GameObjects;
using Microsoft.Xna.Framework;

namespace ClassicUO.Game.Managers.Support;

internal sealed class SupportChestPicker(World world, SupportStatus status)
{
    private const ushort CHEST_GRAPHIC = 0x2DF2;
    private const ushort LOCKPICK_GRAPHIC = 0x14FB;
    private const int SEARCH_RANGE = 20;
    private const int PICK_RANGE = 1;
    private const int SCAN_INTERVAL_MS = 500;
    private const int WALK_TIMEOUT_MS = 20_000;
    private const int REPLY_TIMEOUT_MS = 5_000;
    private const int RETRY_DELAY_MS = 10_000;
    private const int UNLOCKED_DELAY_MS = 5 * 60_000;

    private static readonly Regex UnlockMessage = new(
        @"\byou have unlocked a level\s+([0-9]+)\s+chest\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private enum Phase { Idle, Walking, WaitingForCursor, WaitingForResult }

    private readonly Dictionary<uint, long> _retryAt = new();
    private Phase _phase;
    private uint _serial;
    private Point _walkDestination;
    private long _deadline;
    private long _nextScan;
    private int _map = -1;
    private bool _abandonCursor;

    internal bool IsWaitingForCursor => _phase == Phase.WaitingForCursor;

    private Item? FindChest(uint serial) => world.Items.Get(serial) is
        { IsDestroyed: false, OnGround: true, OriginalGraphic: CHEST_GRAPHIC } chest ? chest : null;

    internal void CheckApproach(PlayerMobile player, SupportAgentSave settings, Mobile? leader, bool interrupted, long now)
    {
        if (_map != world.MapIndex)
        {
            Reset(player);
            _map = world.MapIndex;
        }

        if (_phase == Phase.Idle)
            return;

        if (settings.Class != SupportClass.Thief || now >= _deadline)
        {
            if (settings.Class == SupportClass.Thief && !_abandonCursor)
            {
                string key = _phase switch
                {
                    Phase.WaitingForCursor => "supportagent_status_picktimeout",
                    Phase.WaitingForResult => "supportagent_status_unlocktimeout",
                    _ => "supportagent_status_chestpath"
                };
                status.Problem(key, TazLang.Get(key));
            }
            Cancel(player);
            return;
        }

        // The shard can still confirm an attempt we already sent, even if we have since left.
        if (_phase == Phase.WaitingForResult || (!interrupted && FindChest(_serial) is { } chest
            && IsSafe(player, settings, leader, chest)))
            return;

        if (IsWaitingForCursor)
            _abandonCursor = true;
        else
            Cancel(player);
    }

    internal bool Update(PlayerMobile player, SupportAgentSave settings, Mobile? leader, long now)
    {
        if (IsWaitingForCursor)
            return true;

        if (_phase == Phase.Walking && player.Pathfinder.AutoWalking)
        {
            if (player.Pathfinder.EndPoint == _walkDestination)
                return true;

            Cancel(player);
            return false;
        }

        if (_phase == Phase.WaitingForResult)
            return false;

        if (now < _nextScan)
            return _phase == Phase.Walking;

        _nextScan = now + SCAN_INTERVAL_MS;
        Item? chest;
        if (_phase == Phase.Walking)
        {
            chest = FindChest(_serial);
            if (chest is not { Distance: <= PICK_RANGE } || !chest.HasLineOfSightFrom(player))
            {
                status.Problem("chestpath", TazLang.Get("supportagent_status_chestpath"));
                _retryAt[_serial] = now + RETRY_DELAY_MS;
                Cancel(player);
                return false;
            }
        }
        else
        {
            if (player.Pathfinder.AutoWalking)
                return false;

            foreach ((uint serial, long retryAt) in _retryAt)
                if (now >= retryAt)
                    _retryAt.Remove(serial);

            chest = null;
            int bestDistance = SEARCH_RANGE + 1;
            foreach (Item item in world.Items.Values)
            {
                if (item is not { IsDestroyed: false, OnGround: true, OriginalGraphic: CHEST_GRAPHIC }
                    || item.Distance >= bestDistance || _retryAt.ContainsKey(item.Serial)
                    || !IsSafe(player, settings, leader, item))
                    continue;

                chest = item;
                bestDistance = item.Distance;
            }

            if (chest == null)
                return false;
        }

        if (player.Backpack?.FindItem(LOCKPICK_GRAPHIC) is not { IsDestroyed: false } lockpick)
        {
            status.Problem("lockpicks", TazLang.Get("supportagent_status_nolockpicks"));
            Cancel(player);
            return false;
        }

        _serial = chest.Serial;
        if (chest.Distance > PICK_RANGE || !chest.HasLineOfSightFrom(player))
        {
            if (!player.Pathfinder.WalkTo(chest.X, chest.Y, chest.Z, PICK_RANGE, run: false))
            {
                status.Problem("chestpath", TazLang.Get("supportagent_status_chestpath"));
                _retryAt[_serial] = now + RETRY_DELAY_MS;
                Cancel(player);
                return false;
            }

            _walkDestination = player.Pathfinder.EndPoint;
            _phase = Phase.Walking;
            _deadline = now + WALK_TIMEOUT_MS;
            return true;
        }

        var hold = Client.Game.UO.GameCursor.ItemHold;
        if (GlobalActionCooldown.IsOnCooldown || ObjectActionQueue.Instance.HasPendingMove || hold.Enabled || hold.Dropped)
            return _phase == Phase.Walking;

        _retryAt[_serial] = now + RETRY_DELAY_MS;
        _phase = Phase.WaitingForCursor;
        _deadline = now + REPLY_TIMEOUT_MS;
        _abandonCursor = false;
        status.Show(TazLang.Get("supportagent_status_picking"), SupportStatus.HUE_INFO);
        GlobalActionCooldown.BeginCooldown();
        GameActions.DoubleClick(world, lockpick.Serial, ignoreQueue: true);
        return true;
    }

    internal static bool IsPickCursor(CursorTarget cursor, TargetType type) =>
        type == TargetType.Neutral && cursor is CursorTarget.Object or CursorTarget.Position;

    internal bool TryCursor(CursorTarget cursor, TargetType type, PlayerMobile player, SupportAgentSave settings, Mobile? leader, bool interrupted, long now)
    {
        if (!IsWaitingForCursor || !IsPickCursor(cursor, type) || now >= _deadline)
            return false;

        if (_abandonCursor || interrupted || FindChest(_serial) is not { Distance: <= PICK_RANGE } chest
            || !chest.HasLineOfSightFrom(player) || !IsSafe(player, settings, leader, chest))
        {
            Cancel(player);
            world.TargetManager.CancelTarget(preserveAutoTarget: true);
            return true;
        }

        _phase = Phase.WaitingForResult;
        _deadline = now + REPLY_TIMEOUT_MS;
        world.TargetManager.Target(_serial, preserveAutoTarget: true);
        return true;
    }

    internal void OnJournal(MessageEventArgs message, long now)
    {
        if (_phase != Phase.WaitingForResult || now >= _deadline || _map != world.MapIndex
            || message.TextType is not (TextType.OBJECT or TextType.SYSTEM)
            || (message.Parent != null && message.Parent.Serial != _serial && message.Parent != world.Player)
            || string.IsNullOrEmpty(message.Text))
            return;

        int? level = ParseChestLevel(message.Text);
        if (level == null && !message.Text.Contains("not locked", StringComparison.OrdinalIgnoreCase)
            && !message.Text.Contains("already unlocked", StringComparison.OrdinalIgnoreCase))
            return;

        _retryAt[_serial] = now + UNLOCKED_DELAY_MS;
        _phase = Phase.Idle;
        _serial = 0;

        if (level is int number)
        {
            string announcement = TazLang.Get("supportagent_status_chestunlocked", [number.ToString(CultureInfo.InvariantCulture)]);
            GameActions.Print(world, announcement, SupportStatus.HUE_GOOD);
            status.Show(announcement, SupportStatus.HUE_GOOD);
        }
    }

    internal static int? ParseChestLevel(string text)
    {
        Match match = UnlockMessage.Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out int level) ? level : null;
    }

    internal void Cancel(PlayerMobile player)
    {
        if (_phase == Phase.Walking && player.Pathfinder.AutoWalking && player.Pathfinder.EndPoint == _walkDestination)
            player.Pathfinder.StopAutoWalk();

        _phase = Phase.Idle;
        _serial = 0;
    }

    internal void Reset(PlayerMobile player)
    {
        Cancel(player);
        _retryAt.Clear();
        _nextScan = 0;
    }

    private bool IsSafe(PlayerMobile player, SupportAgentSave settings, Mobile? leader, Item chest)
    {
        if (player.IsPoisoned || (settings.FollowingLeader && leader == null))
            return false;

        SupportFollowSettings follow = settings.ActiveFollow;
        var chestPosition = new Vector2(chest.X, chest.Y);
        if (leader != null && follow.Enabled && leader.DistanceFrom(chestPosition) > follow.MaxLeaderDistance)
            return false;

        SupportCombatSettings combat = settings.ActiveCombat;
        int dangerRange = Math.Max(8, combat.AttackRange);
        foreach (Mobile mobile in world.Mobiles.Values)
        {
            if ((mobile.Distance <= dangerRange || mobile.DistanceFrom(chestPosition) <= dangerRange)
                && SupportAgentManager.IsThreat(mobile, player, settings.LeaderSerial))
                return false;
        }

        return true;
    }
}
