using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The tune-in of an IPTV client (plan <c>m6-iptv</c>, work package decisions 1 and 6): always live HLS whatever the
/// channel's playback mode, serialized per device. The caller has checked user, device and channel
/// (<see cref="ChannelPlayContext"/>).
/// <list type="bullet">
/// <item>Reuse: the device's open viewer (<see cref="LiveSessions.OpenViewerOfDevice"/>) of this channel, on the shared
/// stream and on the profile <see cref="LiveProfiles.Resolve"/> picks now, answers again with a fresh URL after joining
/// the run again (a stopped run restarts); a join refusal is 429 <c>livetv.capacity</c> and leaves the viewer as it is.</item>
/// <item>Otherwise the live HLS tune-in of <see cref="LiveHlsPlayHandler"/>, which replaces the device's open session.
/// When the replaced viewer was on another channel or profile and its run has no counting viewer left
/// (<see cref="LiveSessions.HasCountingViewer"/>), that run stops at once, so zapping does not hold
/// <c>LiveTv:MaxActiveChannels</c>.</item>
/// </list>
/// New and reused viewers are marked IPTV (<see cref="LiveSessions.IsIptv"/>).
/// </summary>
public sealed class LiveIptvTuneIn(
    LiveHlsPlayHandler handler,
    LiveSessions sessions,
    IEnumerable<IChannelRuns> runs)
{
    private readonly LiveHlsPlayHandler _handler = handler;

    private readonly LiveSessions _sessions = sessions;

    private readonly IChannelRuns? _runs = runs.LastOrDefault();

    private readonly Dictionary<Guid, DeviceGate> _gates = [];

    public async Task<LiveTvResult<LivePlay>> TuneAsync(ChannelPlayContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var gate = Enter(context.DeviceId);
        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await _handler.TuneAsync(context, new Steps(this, context, _sessions.OpenViewerOfDevice(context.DeviceId)), cancellationToken)
                    .ConfigureAwait(false);
            }
            finally
            {
                gate.Semaphore.Release();
            }
        }
        finally
        {
            Exit(context.DeviceId, gate);
        }
    }

    private DeviceGate Enter(Guid deviceId)
    {
        lock (_gates)
        {
            if (!_gates.TryGetValue(deviceId, out var gate))
            {
                gate = new DeviceGate();
                _gates[deviceId] = gate;
            }
            gate.Users++;
            return gate;
        }
    }

    private void Exit(Guid deviceId, DeviceGate gate)
    {
        lock (_gates)
        {
            if (--gate.Users == 0)
            {
                _gates.Remove(deviceId);
                gate.Semaphore.Dispose();
            }
        }
    }

    private sealed class DeviceGate
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        public int Users { get; set; }
    }

    private sealed class Steps(LiveIptvTuneIn owner, ChannelPlayContext context, LiveViewer? previous) : ILiveTuneSteps
    {
        public async Task<LiveTvResult<LivePlay>?> ReuseAsync(string profileKey, CancellationToken cancellationToken)
        {
            if (previous is null || previous.UserId != context.Viewer.UserId || previous.ChannelId != context.ChannelId
                || !string.Equals(previous.Profile, profileKey, StringComparison.Ordinal) || !owner._sessions.IsOnSharedStream(previous.ViewerId))
                return null;
            var joined = await owner._handler.JoinAsync(context.ChannelId, profileKey, previous.ViewerId, cancellationToken).ConfigureAwait(false);
            if (!joined.Succeeded)
                return LiveHlsPlayHandler.Fail<LivePlay, ChannelRunInfo>(joined);
            owner._sessions.MarkIptv(previous.ViewerId);
            return LiveTvResult<LivePlay>.Ok(owner._handler.Answer(context.ChannelId, previous.ViewerId, previous.UserId, profileKey));
        }

        public async Task OpenedAsync(Guid viewerId, string profileKey, CancellationToken cancellationToken)
        {
            owner._sessions.MarkIptv(viewerId);
            if (previous?.Profile is not { } abandoned || owner._runs is null
                || (previous.ChannelId == context.ChannelId && string.Equals(abandoned, profileKey, StringComparison.Ordinal)))
                return;
            // Accepted race (work package decision 6): a viewer joining in between rejoins on its next playlist request.
            if (!owner._sessions.HasCountingViewer(previous.ChannelId, abandoned, previous.ViewerId))
                await owner._runs.StopAsync(previous.ChannelId, abandoned, cancellationToken).ConfigureAwait(false);
        }
    }
}
