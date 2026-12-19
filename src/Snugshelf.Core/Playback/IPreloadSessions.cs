namespace Snugshelf.Core.Playback;

/// <summary>
/// Preloaded sessions of client stitching (LIVE_TV "Decision: client-stitching viewer", <c>m6-stitch</c>). A preloaded
/// session (<c>Role = Preloaded</c>) may serve media at once, does not end the current session and counts against no
/// limit until it is promoted. Implemented in its own files, not by editing <c>PlaybackSessionStore</c>.
/// </summary>
public interface IPreloadSessions
{
    /// <summary>
    /// Starts the next program's session for the device of <paramref name="preloadFor"/>, replacing an earlier preloaded
    /// one. 409 <see cref="PlaybackErrors.PreloadInvalid"/> when <paramref name="preloadFor"/> is unknown, ended or another
    /// device's session.
    /// </summary>
    Task<PlaybackResult<SessionStarted>> StartPreloadedAsync(PlaybackStart start, Guid channelId, Guid preloadFor, CancellationToken cancellationToken);

    /// <summary>
    /// Promotes a preloaded session (first progress report, or the end of the current session): it becomes
    /// <c>Normal</c> and counts against the limits, the current session of the device ends with <c>Advanced</c>.
    /// <c>false</c> when the session is not (any more) an open preloaded one.
    /// </summary>
    Task<bool> PromoteAsync(Guid sessionId, CancellationToken cancellationToken);
}
