#nullable enable
using System;
using System.Globalization;
using System.Text.RegularExpressions;
using ClassicUO.Game.Data;
using ClassicUO.Game.UI.Gumps;

namespace ClassicUO.Game.Managers;

internal sealed class PowerhourTimer(World world)
{
    private static readonly Regex Active = new(
        @"\byour personal\s+(?:(?<kind>[\w -]+?)\s+)?power\s*hour\s+is\s+currently\s+active\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Remaining = new(
        @"\bremaining\s+minutes\s+left\s*:\s*(?<minutes>[0-9]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Inactive = new(
        @"\b(?:no personal .{0,40}?power\s*hour|your personal .{0,40}?power\s*hour\s+is\s+(?:currently\s+)?not\s+(?:currently\s+)?active|you can start (?:a |your )?(?:new )?personal .{0,40}?power\s*hour)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ServerWide = new(
        @"\bserver[-\s]+wide\s+power\s*hour\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private string? _pendingKind;
    private long _pendingUntil;
    private CoolDownBar? _bar;

    internal (string Kind, int Minutes)? ReadStatus(string text, long now)
    {
        string line = Regex.Replace(text, @"\s+", " ").Trim();
        if (Inactive.IsMatch(line))
        {
            _pendingKind = null;
            return ("", 0);
        }

        Match active = Active.Match(line);
        if (active.Success)
        {
            _pendingKind = active.Groups["kind"].Value.Trim();
            _pendingUntil = now + 3000;
            line = line[(active.Index + active.Length)..];
        }

        if (_pendingKind == null)
            return null;

        Match remaining = Remaining.Match(line);
        Match server = ServerWide.Match(line);
        if (now > _pendingUntil || (server.Success && (!remaining.Success || server.Index < remaining.Index)))
        {
            _pendingKind = null;
            return null;
        }

        if (!remaining.Success || !int.TryParse(remaining.Groups["minutes"].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out int minutes) || minutes > 60)
            return null;

        string kind = _pendingKind;
        _pendingKind = null;
        return (kind, minutes);
    }

    internal void OnMessage(object? sender, MessageEventArgs message)
    {
        if (message.TextType != TextType.SYSTEM || !world.InGame ||
            ReadStatus(message.Text, Environment.TickCount64) is not { } status)
            return;

        if (status.Minutes == 0)
        {
            _bar?.Dispose();
            _bar = null;
            return;
        }

        if (_bar is not { IsDisposed: false })
            _bar = CoolDownBarManager.CreateCoolDownBar(world, TimeSpan.FromHours(1), "Personal PH", 0x0059, replace: false);

        if (_bar == null)
            return;

        _bar.ShowEstimatedMinutes = true;
        _bar.SetTooltip(string.IsNullOrEmpty(status.Kind)
            ? "Personal Powerhour · estimated from .ph"
            : $"Personal {status.Kind} Powerhour · estimated from .ph");
        _bar.Update(currentValue: TimeSpan.FromMinutes(status.Minutes));
    }

    internal void Reset()
    {
        _pendingKind = null;
        _bar?.Dispose();
        _bar = null;
    }
}
