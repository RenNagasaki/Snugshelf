using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>Eine aktive Session (oder ein laufender Start), wie sie für die Limits zählt (D30).</summary>
public readonly record struct SessionSlot(Guid UserId, PlaybackMode Mode);

/// <summary>Grenzen eines Users (Stand des letzten <c>decide</c> oder <c>ApplyUserLimits</c>, B-1). Leer/0 = unbegrenzt (D39).</summary>
public readonly record struct UserLimits(int? MaxStreams, int? MaxTranscodes);

/// <summary>
/// Regeln des Session-Registers ohne Zustand (D30, PLAYBACK „Fortschritt und Gesehen“), damit sie ohne DB testbar sind.
/// <list type="bullet">
/// <item>Aktiv: letzte gezählte Aktivität höchstens <c>Playback:ActiveStreamSeconds</c> her und nicht länger als
/// <c>Playback:PausedActiveMinutes</c> pausiert, sonst ruhend.</item>
/// <item>Gezählte Aktivität: Medien-Abruf ohne Pause, Progress ohne Pause, Progress mit Pause bis
/// <c>PausedActiveMinutes</c> ab <c>PausedSince</c>.</item>
/// <item>Idle (→ <c>Timeout</c>): letzte gezählte Aktivität länger als <c>Playback:StreamIdleHours</c> her.</item>
/// <item>Limits zählen nur aktive Sessions: <c>MaxStreams</c> je User, <c>MaxTranscodes</c> je User und
/// <c>Playback:ServerMaxTranscodes</c> über alle User nur im Modus Transcode (Remux zählt nur für <c>MaxStreams</c>).</item>
/// </list>
/// </summary>
public static class SessionRules
{
    public static SessionState StateOf(PlaybackSettings settings, DateTimeOffset lastActivity, DateTimeOffset? pausedSince, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (pausedSince is { } paused && now - paused > TimeSpan.FromMinutes(settings.PausedActiveMinutes))
            return SessionState.Dormant;
        return now - lastActivity <= TimeSpan.FromSeconds(settings.ActiveStreamSeconds) ? SessionState.Active : SessionState.Dormant;
    }

    /// <summary>Zählt ein Progress als Aktivität? Ohne Pause immer, mit Pause bis <c>PausedActiveMinutes</c> ab <paramref name="pausedSince"/>.</summary>
    public static bool ProgressCounts(PlaybackSettings settings, DateTimeOffset? pausedSince, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return pausedSince is not { } paused || now - paused <= TimeSpan.FromMinutes(settings.PausedActiveMinutes);
    }

    public static bool IsIdle(PlaybackSettings settings, DateTimeOffset lastActivity, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return now - lastActivity > TimeSpan.FromHours(settings.StreamIdleHours);
    }

    /// <summary>
    /// Darf eine Session des Users im Modus <paramref name="mode"/> aktiv sein, wenn <paramref name="others"/> (ohne sie
    /// selbst) schon aktiv sind?
    /// </summary>
    public static bool Allows(Guid userId, PlaybackMode mode, IReadOnlyCollection<SessionSlot> others, UserLimits limits, int? serverMaxTranscodes)
    {
        ArgumentNullException.ThrowIfNull(others);
        var own = others.Where(o => o.UserId == userId).ToList();
        if (Reached(limits.MaxStreams, own.Count))
            return false;
        if (mode != PlaybackMode.Transcode)
            return true;
        return !Reached(limits.MaxTranscodes, own.Count(o => o.Mode == PlaybackMode.Transcode))
            && !Reached(serverMaxTranscodes, others.Count(o => o.Mode == PlaybackMode.Transcode));
    }

    private static bool Reached(int? limit, int count) => limit is > 0 && count >= limit.Value;
}
