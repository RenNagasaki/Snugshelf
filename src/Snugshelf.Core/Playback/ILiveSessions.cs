using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Sessions of live HLS viewers (LIVE_TV "Decision: live HLS viewer", <c>m6-livehls</c>): a normal
/// <c>PlaybackSession</c> with <c>ChannelId</c>, <c>Role = Live</c>, <c>Mode = Live</c> and the <c>ViewerId</c> of the
/// <c>l1</c> token, for the item of the program on screen. A viewer of the shared stream (<c>Mode = Live</c>) counts against
/// <c>MaxStreams</c> only; during a timeshift the session has <c>Mode = Transcode</c> and also counts against
/// <c>MaxTranscodes</c> and <c>ServerMaxTranscodes</c> (D136). Implemented in its own files, not by editing
/// <c>PlaybackSessionStore</c>.
/// </summary>
public interface ILiveSessions
{
    /// <summary>
    /// Starts the viewer's session; ends every open session of the device with <c>Replaced</c> like a normal start.
    /// 429 <see cref="PlaybackErrors.LimitReached"/> over <c>MaxStreams</c>.
    /// </summary>
    Task<PlaybackResult<LiveSessionStarted>> StartAsync(LiveSessionStart start, CancellationToken cancellationToken);

    /// <summary>
    /// At a program boundary the viewer passed: ends the current session with <c>Advanced</c> and opens the next one for the
    /// same device and viewer in one transaction. 404 <see cref="PlaybackErrors.SessionNotFound"/> when the viewer has no
    /// open session.
    /// </summary>
    Task<PlaybackResult<LiveSessionStarted>> AdvanceAsync(LiveSessionAdvance advance, CancellationToken cancellationToken);

    /// <summary>
    /// Enters a timeshift (<see cref="PlaybackMode.Transcode"/>) or returns to the shared stream (<see cref="PlaybackMode.Live"/>)
    /// for the viewer's open session. Entering checks <c>MaxTranscodes</c> and <c>ServerMaxTranscodes</c> (429
    /// <see cref="PlaybackErrors.LimitReached"/>); 404 <see cref="PlaybackErrors.SessionNotFound"/> without an open session.
    /// <see cref="AdvanceAsync"/> carries the current mode over to the next session.
    /// </summary>
    Task<PlaybackResult<LiveSessionStarted>> SetModeAsync(LiveSessionMode change, CancellationToken cancellationToken);

    /// <summary>The open session of a viewer id (also after a restart, the id is persisted), or <c>null</c>.</summary>
    ValueTask<Guid?> ResolveViewerAsync(Guid viewerId, CancellationToken cancellationToken);
}

/// <summary>
/// Start of a live session. <see cref="PositionTicks"/> is the offset into the program at tune-in (start-past-threshold
/// rule of D28). <see cref="MaxStreams"/> as in <see cref="PlaybackStart"/>.
/// </summary>
public sealed record LiveSessionStart(
    Guid UserId,
    Guid DeviceId,
    Guid ChannelId,
    Guid ItemId,
    Guid MediaVersionId,
    long PositionTicks,
    bool IsRemote,
    int? MaxStreams = null);

/// <summary>The next program of a viewer at a boundary; <see cref="PositionTicks"/> is its in-point.</summary>
public sealed record LiveSessionAdvance(Guid ViewerId, Guid ItemId, Guid MediaVersionId, long PositionTicks);

/// <summary>Mode change of a viewer's session; <see cref="MaxTranscodes"/> as in <see cref="PlaybackStart"/>.</summary>
public sealed record LiveSessionMode(Guid ViewerId, PlaybackMode Mode, int? MaxTranscodes = null);

/// <summary>The session now open for <see cref="ViewerId"/>.</summary>
public sealed record LiveSessionStarted(Guid SessionId, Guid ViewerId);
