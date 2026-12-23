using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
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
        var played = await TuneAsync(context, null, cancellationToken).ConfigureAwait(false);
        return played.Value is { } live
            ? LiveTvResult<ChannelPlayResponse>.Ok(new ChannelPlayResponse(LiveTvPlayback.LiveHls, Live: live))
            : Fail<ChannelPlayResponse, LivePlay>(played);
    }

    /// <summary>
    /// The live HLS tune-in of <see cref="PlayAsync"/>; <paramref name="steps"/> (IPTV) may answer with an existing viewer
    /// once the profile is known and acts on the new viewer right after its session opened, before the join.
    /// </summary>
    internal async Task<LiveTvResult<LivePlay>> TuneAsync(ChannelPlayContext context, ILiveTuneSteps? steps, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_runs is null)
            return NotImplemented<LivePlay>();
        var userId = context.Viewer.UserId;
        var now = await channels.NowAsync(context.Viewer, context.ChannelId, null, cancellationToken).ConfigureAwait(false);
        if (now.Value is not { } current)
            return Fail<LivePlay, NowView>(now);
        var channel = await channels.GetAsync(context.Viewer, context.ChannelId, cancellationToken).ConfigureAwait(false);
        if (channel.Value is not { } view)
            return Fail<LivePlay, ChannelView>(channel);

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
            return LiveTvResult<LivePlay>.Fail(503, LiveTvErrors.SchedulePending, "No program with a playable item within the horizon yet.",
                ProblemText.Of("problems.channel.schedule_pending.no_playable_program"));

        var (maxStreams, _, maxRemoteBitrate) = await sessions.LimitsAsync(userId, cancellationToken).ConfigureAwait(false);
        var limit = LiveProfiles.EffectiveLimit(context.Request.MaxBitrate, context.IsRemote, maxRemoteBitrate);
        var profile = profiles.Resolve(context.Request.Profile, view.ProfileKey, view.LowProfileKey, limit);
        if (profile.Value is not { } profileKey)
            return Fail<LivePlay, string>(profile);
        if (steps is not null && await steps.ReuseAsync(profileKey, cancellationToken).ConfigureAwait(false) is { } reused)
            return reused;

        var position = program.PositionAt(serverTime);
        var started = await sessions.StartViewerAsync(
            new LiveSessionStart(userId, context.DeviceId, context.ChannelId, itemId, version, position, context.IsRemote, maxStreams),
            profileKey, program, cancellationToken).ConfigureAwait(false);
        if (started.Value is not { } session)
            return LiveTvResult<LivePlay>.Fail(started.Failure!);
        if (steps is not null)
            await steps.OpenedAsync(session.ViewerId, profileKey, cancellationToken).ConfigureAwait(false);

        var joined = await JoinAsync(context.ChannelId, profileKey, session.ViewerId, cancellationToken).ConfigureAwait(false);
        if (!joined.Succeeded)
        {
            await registry.StopAsync(session.SessionId, userId, isAdmin: false, cancellationToken).ConfigureAwait(false);
            return Fail<LivePlay, ChannelRunInfo>(joined);
        }
        return LiveTvResult<LivePlay>.Ok(Answer(context.ChannelId, session.ViewerId, userId, profileKey));
    }

    /// <summary>Joins the run of the channel and profile; a failed run of the key is stopped first, so the join starts a fresh one.</summary>
    internal async Task<LiveTvResult<ChannelRunInfo>> JoinAsync(Guid channelId, string profileKey, Guid viewerId, CancellationToken cancellationToken)
    {
        if (_runs is null)
            return NotImplemented<ChannelRunInfo>();
        if (_streams?.RunState(channelId, profileKey) == LiveRunState.Failed)
            await _runs.StopAsync(channelId, profileKey, cancellationToken).ConfigureAwait(false);
        return await _runs.JoinAsync(channelId, profileKey, viewerId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The answer for a viewer: a freshly signed playlist URL and the server time.</summary>
    internal LivePlay Answer(Guid channelId, Guid viewerId, Guid userId, string profileKey) =>
        new(viewerId, LivePaths.Playlist(channelId, signer.SignViewer(viewerId, userId), profileKey), profileKey, time.GetUtcNow());

    internal static LiveTvResult<TResult> Fail<TResult, T>(LiveTvResult<T> failed) => LiveTvResult<TResult>.Fail(failed);

    /// <summary>501 without a live runtime.</summary>
    internal static LiveTvResult<T> NotImplemented<T>() =>
        LiveTvResult<T>.Fail(501, LiveStreamCodes.NotImplemented, "Live HLS channel runs are not available yet.",
            ProblemText.Of("problems.request.not_implemented.livetv_runs"));
}

/// <summary>Hooks of an IPTV tune-in into <see cref="LiveHlsPlayHandler.TuneAsync"/>.</summary>
internal interface ILiveTuneSteps
{
    /// <summary>An answer with an existing viewer for the resolved profile, or <c>null</c> to open a new viewer.</summary>
    Task<LiveTvResult<LivePlay>?> ReuseAsync(string profileKey, CancellationToken cancellationToken);

    /// <summary>The new viewer's session is open (the device's previous one ended); the run is not joined yet.</summary>
    Task OpenedAsync(Guid viewerId, string profileKey, CancellationToken cancellationToken);
}
