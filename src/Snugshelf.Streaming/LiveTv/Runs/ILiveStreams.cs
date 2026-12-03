using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The live HLS runtime as the stream and viewer routes see it (plan <c>m6-livehls</c> D-3): playlists, inits and segments
/// of the shared stream per channel and profile and of a viewer's timeshift stream, the run state and viewer activity.
/// Implemented by the channel runs; without a registration the stream routes answer 501.
/// <list type="bullet">
/// <item>404 <c>request.not_found</c> outside the window, for an unknown init hash or an unknown <c>rev</c>.</item>
/// <item>503 <c>server.unavailable</c> after the bounded real-clock wait for a segment, and at once for a failed run.</item>
/// </list>
/// </summary>
public interface ILiveStreams
{
    Task<LiveStreamAnswer> PlaylistAsync(LiveStreamKey key, CancellationToken cancellationToken);

    Task<LiveStreamAnswer> InitAsync(LiveStreamKey key, string initHash, CancellationToken cancellationToken);

    Task<LiveStreamAnswer> SegmentAsync(LiveStreamKey key, long sequence, CancellationToken cancellationToken);

    /// <summary>Starts the viewer's timeshift stream at <paramref name="at"/> and replaces an earlier one of the viewer.</summary>
    Task<LiveTvResult<LiveShiftStarted>> StartShiftAsync(Guid channelId, Guid viewerId, DateTimeOffset at, CancellationToken cancellationToken);

    Task StopShiftAsync(Guid viewerId, CancellationToken cancellationToken);

    LiveRunState RunState(Guid channelId, string profile);

    /// <summary>Records viewer activity: every stream request and every progress report.</summary>
    void Touch(Guid viewerId);
}

/// <summary>State of the run of one channel and profile.</summary>
public enum LiveRunState
{
    None,
    Running,
    Failed,
}

/// <summary>
/// One stream of a viewer: the shared stream of <see cref="Profile"/> (with <see cref="ShiftRev"/> null) or the viewer's
/// timeshift stream <see cref="ShiftRev"/> (with <see cref="Profile"/> null).
/// </summary>
public sealed record LiveStreamKey(Guid ChannelId, Guid ViewerId, string? Profile, string? ShiftRev);

/// <summary>
/// Answer of a stream request: <see cref="Status"/> 200 with <see cref="Playlist"/> or <see cref="Files"/> (fragment files of a
/// segment, or the init file, in order), else the status with <see cref="Code"/>. <see cref="FirstFragmentAt"/> is the
/// program date-time of a segment's first fragment and drives the boundary advance of the viewer.
/// </summary>
public sealed record LiveStreamAnswer(int Status, string? Code = null, string? Playlist = null,
    IReadOnlyList<string>? Files = null, DateTimeOffset? FirstFragmentAt = null);

/// <summary>A started timeshift stream: its revision and the program date-time of its first segment.</summary>
public sealed record LiveShiftStarted(string Rev, DateTimeOffset StartsAt);

/// <summary>
/// The general problem codes of the live routes and the runtime (the host's <c>ProblemCodes</c>, which Streaming cannot
/// reference); no new code.
/// </summary>
public static class LiveStreamCodes
{
    public const string NotFound = "request.not_found";

    public const string Unavailable = "server.unavailable";

    public const string NotImplemented = "request.not_implemented";
}
