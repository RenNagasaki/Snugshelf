using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// Session transitions of Live TV (M6 wave 0d, LIVE_TV "Wave 0d additions"), Streaming-internal: the only callers are
/// the <see cref="IPreloadSessions"/> and <see cref="ILiveSessions"/> implementations. Implemented by
/// <see cref="SessionRegistry"/> with the same locks, limits and events as a start; the database part is
/// <c>PlaybackSessionStore</c>. Frozen for wave 2.
/// </summary>
public interface ISessionTransitions
{
    /// <summary>
    /// Opens a session with a role and a replacement policy (<see cref="SessionOpenRules"/>, invalid combinations throw
    /// <see cref="ArgumentException"/>). Limits by role without the sessions the call ends (429
    /// <c>playback.limit_reached</c>); ending and inserting in one transaction (409 <c>playback.session_conflict</c> after
    /// one retry). <see cref="SessionReplacement.Advance"/>: 409 <c>playback.session_not_replaceable</c> for another
    /// user's or device's session, 404 <c>playback.session_not_found</c> for an ended one, except that a session ended
    /// <c>Advanced</c> with the same <see cref="SessionOpen.ViewerId"/> returns the viewer's open successor without a write.
    /// </summary>
    Task<PlaybackResult<SessionStarted>> OpenAsync(SessionOpen open, CancellationToken cancellationToken);

    /// <summary>
    /// An open preloaded session becomes <c>Normal</c>, the device's current session ends <c>Advanced</c> (one
    /// transaction). Never refused by a limit; <c>false</c> for a session that is not an open preloaded one.
    /// </summary>
    Task<bool> PromoteAsync(Guid sessionId, CancellationToken cancellationToken);

    /// <summary>
    /// Changes the mode of an open <c>Live</c> session (other roles throw <see cref="ArgumentException"/>). 429 over the
    /// limits of the new mode, 404 when not open. <paramref name="maxTranscodes"/> <c>null</c> = the cached limits.
    /// </summary>
    Task<PlaybackResult<SessionStarted>> SetModeAsync(Guid sessionId, PlaybackMode mode, int? maxTranscodes, CancellationToken cancellationToken);

    /// <summary>The open session of a live viewer id, or <c>null</c>.</summary>
    Guid? FindByViewer(Guid viewerId);

    /// <summary>
    /// Takes a server-wide transcode slot for a shared channel run (<c>Playback:ServerMaxTranscodes</c>, no user limits).
    /// Idempotent per key; empty or 0 = always granted. The holder releases it in <c>finally</c>.
    /// </summary>
    bool TryAcquireRunSlot(string key);

    void ReleaseRunSlot(string key);
}

/// <summary>Input of <see cref="ISessionTransitions.OpenAsync"/>; <see cref="PlaybackStart.SessionId"/> must be <c>null</c>.</summary>
public sealed record SessionOpen(
    PlaybackStart Start,
    PlaybackSessionRole Role,
    SessionReplacement Replace,
    Guid? ChannelId = null,
    Guid? ViewerId = null,
    Guid? AdvanceFrom = null);

/// <summary>Which open sessions of the device an open ends.</summary>
public enum SessionReplacement
{
    /// <summary>Every open session of the device ends <c>Replaced</c> (like a start). Role <c>Normal</c> or <c>Live</c>.</summary>
    Device,

    /// <summary>Only the device's open preloaded session ends <c>Replaced</c>. Role <c>Preloaded</c>.</summary>
    PreloadedOfDevice,

    /// <summary><see cref="SessionOpen.AdvanceFrom"/> ends <c>Advanced</c>, nothing else. Role <c>Normal</c> or <c>Live</c>.</summary>
    Advance,
}

/// <summary>Valid combinations of <see cref="SessionOpen"/>; anything else is a caller bug.</summary>
public static class SessionOpenRules
{
    public static void Validate(SessionOpen open)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(open.Start);
        if (open.Start.SessionId is not null)
            throw new ArgumentException("An open never re-decides an existing session.", nameof(open));
        var roleFits = open.Replace switch
        {
            SessionReplacement.PreloadedOfDevice => open.Role == PlaybackSessionRole.Preloaded,
            SessionReplacement.Device or SessionReplacement.Advance => open.Role is PlaybackSessionRole.Normal or PlaybackSessionRole.Live,
            _ => false,
        };
        if (!roleFits)
            throw new ArgumentException($"Role {open.Role} does not fit the replacement {open.Replace}.", nameof(open));
        if ((open.Replace == SessionReplacement.Advance) != open.AdvanceFrom.HasValue)
            throw new ArgumentException("AdvanceFrom is set exactly for an advance.", nameof(open));
    }
}
