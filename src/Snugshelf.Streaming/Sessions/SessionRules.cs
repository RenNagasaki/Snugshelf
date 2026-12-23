using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>Eine aktive Session (oder ein laufender Start), wie sie für die Limits zählt (D30); <see cref="Role"/> nach D136.</summary>
public readonly record struct SessionSlot(Guid UserId, PlaybackMode Mode, PlaybackSessionRole Role);

/// <summary>Which limit refuses a session: the user's <c>MaxStreams</c> or <c>MaxTranscodes</c>, or <c>Playback:ServerMaxTranscodes</c>.</summary>
public enum SessionLimitKind
{
    Streams,
    Transcodes,
    ServerTranscodes,
}

/// <summary>A refused slot (429 <c>playback.limit_reached</c>): the limit and its value.</summary>
public readonly record struct SessionLimitRefusal(SessionLimitKind Kind, int Max);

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
/// <item>By role (D136): a <c>Preloaded</c> session counts against no limit, a <c>Live</c> session against
/// <c>MaxStreams</c> only (its transcode is shared and counted per channel run).</item>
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
    /// Darf <paramref name="candidate"/> aktiv sein, wenn <paramref name="others"/> (ohne sie selbst) schon aktiv sind?
    /// </summary>
    public static bool Allows(SessionSlot candidate, IReadOnlyCollection<SessionSlot> others, UserLimits limits, int? serverMaxTranscodes) =>
        Refusal(candidate, others, limits, serverMaxTranscodes) is null;

    /// <summary>The first limit that refuses <paramref name="candidate"/> (as <see cref="Allows"/>), or <c>null</c>.</summary>
    public static SessionLimitRefusal? Refusal(SessionSlot candidate, IReadOnlyCollection<SessionSlot> others, UserLimits limits, int? serverMaxTranscodes)
    {
        ArgumentNullException.ThrowIfNull(others);
        if (candidate.Role == PlaybackSessionRole.Preloaded)
            return null;
        var counted = others.Where(o => o.Role != PlaybackSessionRole.Preloaded).ToList();
        var own = counted.Where(o => o.UserId == candidate.UserId).ToList();
        if (Reached(limits.MaxStreams, own.Count))
            return new SessionLimitRefusal(SessionLimitKind.Streams, limits.MaxStreams!.Value);
        if (!IsTranscode(candidate))
            return null;
        if (Reached(limits.MaxTranscodes, own.Count(IsTranscode)))
            return new SessionLimitRefusal(SessionLimitKind.Transcodes, limits.MaxTranscodes!.Value);
        return Reached(serverMaxTranscodes, counted.Count(IsTranscode))
            ? new SessionLimitRefusal(SessionLimitKind.ServerTranscodes, serverMaxTranscodes!.Value)
            : null;
    }

    /// <summary>
    /// An unpromoted preloaded session ends <c>Timeout</c> once <c>StartedAt + LiveTv:PreloadTimeoutSeconds</c> lies before
    /// <paramref name="now"/> (exactly at the limit it is still open).
    /// </summary>
    public static bool PreloadExpired(DateTimeOffset startedAt, int timeoutSeconds, DateTimeOffset now) =>
        startedAt + TimeSpan.FromSeconds(timeoutSeconds) < now;

    private static bool IsTranscode(SessionSlot slot) => slot.Mode == PlaybackMode.Transcode;

    private static bool Reached(int? limit, int count) => limit is > 0 && count >= limit.Value;
}
