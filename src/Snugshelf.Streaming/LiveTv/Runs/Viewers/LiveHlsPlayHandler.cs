using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// <c>POST /channels/{id}/play</c> in live HLS mode (work package Scope 9):
/// <list type="number">
/// <item>The program at the server time through <see cref="ILiveTvChannels.NowAsync"/> (503 <c>channel.schedule_pending</c>
/// like <c>now</c>). Without an item, the session is opened for the next program with an item within the horizon at its
/// in-point and the URL plays the slate of the shared stream; none within the horizon is 503 as well.</item>
/// <item>The profile through <see cref="LiveProfiles"/> with the viewer's effective bitrate limit (409
/// <c>livetv.bitrate_limit</c>).</item>
/// <item>The session through <see cref="LiveSessions"/> (429 <c>playback.limit_reached</c>), then
/// <see cref="IChannelRuns.JoinAsync"/>; a refusal (429 <c>livetv.capacity</c>) ends the just opened session <c>Stopped</c>.
/// A failed run of the key is stopped first, so the join starts a fresh one.</item>
/// </list>
/// The answer carries the signed playlist URL (<see cref="LivePaths"/>). Without a registered <see cref="IChannelRuns"/>
/// the handler answers 501 and opens no session.
/// </summary>
public sealed class LiveHlsPlayHandler(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ILiveTvChannels channels,
    LiveSessions sessions,
    LiveProfiles profiles,
    ISessionRegistry registry,
    IMediaUrlSigner signer,
    IEnumerable<IChannelRuns> runs,
    IEnumerable<ILiveStreams> streams,
    SnugshelfSettings settings,
    TimeProvider time) : IChannelPlayHandler
{
    private readonly IChannelRuns? _runs = runs.LastOrDefault();

    private readonly ILiveStreams? _streams = streams.LastOrDefault();

    public LiveTvPlayback Mode => LiveTvPlayback.LiveHls;

    public async Task<LiveTvResult<ChannelPlayResponse>> PlayAsync(ChannelPlayContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_runs is null)
            return LiveTvResult<ChannelPlayResponse>.Fail(501, LiveStreamCodes.NotImplemented, "Live HLS channel runs are not available yet.");
        var userId = context.Viewer.UserId;
        var now = await channels.NowAsync(context.Viewer, context.ChannelId, null, cancellationToken).ConfigureAwait(false);
        if (now.Value is not { } current)
            return Fail(now);
        var channel = await channels.GetAsync(context.Viewer, context.ChannelId, cancellationToken).ConfigureAwait(false);
        if (channel.Value is not { } view)
            return Fail(channel);

        var serverTime = current.ServerTime;
        LiveProgram? program;
        Guid? versionId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            program = await LivePrograms.ByIdAsync(db, current.Program.Id, cancellationToken).ConfigureAwait(false);
            if (program is { ItemId: null })
            {
                program = await LivePrograms.NextWithItemAsync(db, context.ChannelId, program.EndsAt,
                    serverTime.AddHours(settings.LiveTv.HorizonHours), cancellationToken).ConfigureAwait(false);
            }
            versionId = program is null ? null : await LivePrograms.VersionOfAsync(db, program, cancellationToken).ConfigureAwait(false);
        }
        if (program?.ItemId is not { } itemId || versionId is not { } version)
            return LiveTvResult<ChannelPlayResponse>.Fail(503, LiveTvErrors.SchedulePending, "No program with a playable item within the horizon yet.");

        var (maxStreams, _, maxRemoteBitrate) = await sessions.LimitsAsync(userId, cancellationToken).ConfigureAwait(false);
        var limit = LiveProfiles.EffectiveLimit(context.Request.MaxBitrate, context.IsRemote, maxRemoteBitrate);
        var profile = profiles.Resolve(context.Request.Profile, view.ProfileKey, view.LowProfileKey, limit);
        if (profile.Value is not { } profileKey)
            return Fail(profile);

        var position = program.PositionAt(serverTime);
        var started = await sessions.StartViewerAsync(
            new LiveSessionStart(userId, context.DeviceId, context.ChannelId, itemId, version, position, context.IsRemote, maxStreams),
            profileKey, program, cancellationToken).ConfigureAwait(false);
        if (started.Value is not { } session)
            return LiveTvResult<ChannelPlayResponse>.Fail(started.Failure!.Status, started.Failure.Code, started.Failure.Message);

        if (_streams?.RunState(context.ChannelId, profileKey) == LiveRunState.Failed)
            await _runs.StopAsync(context.ChannelId, profileKey, cancellationToken).ConfigureAwait(false);
        var joined = await _runs.JoinAsync(context.ChannelId, profileKey, session.ViewerId, cancellationToken).ConfigureAwait(false);
        if (!joined.Succeeded)
        {
            await registry.StopAsync(session.SessionId, userId, isAdmin: false, cancellationToken).ConfigureAwait(false);
            return Fail(joined);
        }
        var url = LivePaths.Playlist(context.ChannelId, signer.SignViewer(session.ViewerId, userId), profileKey);
        return LiveTvResult<ChannelPlayResponse>.Ok(new ChannelPlayResponse(LiveTvPlayback.LiveHls,
            Live: new LivePlay(session.ViewerId, url, profileKey, time.GetUtcNow())));
    }

    private static LiveTvResult<ChannelPlayResponse> Fail<T>(LiveTvResult<T> failed) =>
        LiveTvResult<ChannelPlayResponse>.Fail(failed.Status, failed.Code!, failed.Message ?? failed.Code!);
}
