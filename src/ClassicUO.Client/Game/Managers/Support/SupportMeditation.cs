#nullable enable

using System;
using ClassicUO.Game.Managers.Trainer;

namespace ClassicUO.Game.Managers.Support;

/// <summary>
/// Follows the helper's meditation trance from the shard's system messages, so the helper can hold still while it
/// lasts and not retry while the shard would refuse. Owned by <see cref="SupportAgentManager" />; game thread only.
/// </summary>
/// <remarks>
/// The shard ends the trance when the character moves, is hurt or poisoned, enters war mode or reaches full mana,
/// and only allows a new trance 30 s after the last one started.
/// </remarks>
internal sealed class SupportMeditation
{
    #region Public accessors

    /// <summary>Skill index of Meditation.</summary>
    public const int SKILL_ID = 46;

    #endregion

    #region Private members

    /// <summary>The shard's wait between trances, counted from the start of the last one, plus a margin.</summary>
    private const int TRANCE_COOLDOWN_MS = 31_000;

    /// <summary>After "you must wait", try again this much later.</summary>
    private const int WAIT_RETRY_MS = 10_000;

    /// <summary>After a refusal the helper can't fix itself (item in hand, armour), retry this much later.</summary>
    private const int BLOCKED_RETRY_MS = 60_000;

    /// <summary>A trance whose end line was missed is assumed over after this long.</summary>
    private const int TRANCE_GIVE_UP_MS = 5 * 60_000;

    private const string WAIT_LINE = "You must wait some time before being able to meditate again";

    /// <summary>Refusals that won't clear by waiting a few seconds; the shard's reason is shown to the player.</summary>
    private static readonly string[] BLOCKED_LINES =
    [
        "You can't meditate with something in your hands",
        "Regenerative forces cannot penetrate your armor"
    ];

    // Start and end lines are shared with the Trainer, which tracks the same trance.
    private static readonly TrainerBusyRule TRANCE_LINES = TrainerCatalog.Find("meditation")!.Busy!;

    private long _activeUntil;
    private long _retryAt;

    #endregion

    #region Public methods

    /// <summary>Whether a trance is running.</summary>
    /// <param name="now">Current <see cref="Time.Ticks" />.</param>
    /// <returns>True from the trance's start line until its end line.</returns>
    public bool IsActive(long now) => now < _activeUntil;

    /// <summary>Whether the shard would accept a new trance now, as far as its messages tell.</summary>
    /// <param name="now">Current <see cref="Time.Ticks" />.</param>
    /// <returns>True when no trance is running and no wait is pending.</returns>
    public bool CanStart(long now) => !IsActive(now) && now >= _retryAt;

    /// <summary>Reads one of the helper's system messages.</summary>
    /// <param name="text">The message text.</param>
    /// <param name="now">Current <see cref="Time.Ticks" />.</param>
    /// <returns>The refusal text when the shard refused for a reason the player must fix; otherwise null.</returns>
    public string? OnSystemMessage(string text, long now)
    {
        if (text.Contains(TRANCE_LINES.Start, StringComparison.OrdinalIgnoreCase))
        {
            _activeUntil = now + TRANCE_GIVE_UP_MS;
            _retryAt = now + TRANCE_COOLDOWN_MS;
            return null;
        }

        foreach (string end in TRANCE_LINES.Ends)
        {
            if (text.Contains(end, StringComparison.OrdinalIgnoreCase))
            {
                _activeUntil = 0;
                return null;
            }
        }

        if (text.Contains(WAIT_LINE, StringComparison.OrdinalIgnoreCase))
        {
            _retryAt = Math.Max(_retryAt, now + WAIT_RETRY_MS);
            return null;
        }

        foreach (string blocked in BLOCKED_LINES)
        {
            if (text.Contains(blocked, StringComparison.OrdinalIgnoreCase))
            {
                _retryAt = Math.Max(_retryAt, now + BLOCKED_RETRY_MS);
                return blocked;
            }
        }

        return null;
    }

    /// <summary>Forgets the trance and any wait, e.g. when the helper is turned off.</summary>
    public void Reset()
    {
        _activeUntil = 0;
        _retryAt = 0;
    }

    #endregion
}
