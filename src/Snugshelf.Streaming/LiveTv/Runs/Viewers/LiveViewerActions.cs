using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Timeshift start, back to live and leave of a live viewer (work package Scope 7 and 8, plan D-7), behind the signed-in
/// viewer routes. A viewer of another user or channel, or one without an open session, is 404
/// <see cref="PlaybackErrors.SessionNotFound"/>. Runs under the viewer's lock. Without a registered runtime
/// (<see cref="IChannelRuns"/>, <see cref="ILiveStreams"/>) timeshift answers 501.
/// </summary>
public sealed class LiveViewerActions(
    IDbContextFactory<SnugshelfDbContext> contexts,
    LiveSessions sessions,
    ISessionTransitions transitions,
    ISessionRegistry registry,
    IMediaUrlSigner signer,
    IEnumerable<IChannelRuns> runs,
    IEnumerable<ILiveStreams> streams,
    TimeProvider time)
{
    private readonly IChannelRuns? _runs = runs.LastOrDefault();

    private readonly ILiveStreams? _streams = streams.LastOrDefault();

    /// <summary>
    /// <c>at</c> in the current program: the session goes to <c>Transcode</c> (429 over the limits). <c>at</c> from the start
    /// of the last content program up to the current program: a session for the program covering <c>at</c> is opened for
    /// the same viewer (policy <c>Device</c>, mode <c>Transcode</c>). Anything else is 404 <c>request.not_found</c>. Then the
    /// timeshift stream starts; on its failure the viewer goes back to live at the current program (mode <c>Live</c>, or a
    /// new live session when a session for an earlier program was opened) and stays in the run; on success it leaves the run.
    /// </summary>
    public async Task<LiveTvResult<LiveTimeshiftView>> StartTimeshiftAsync(Guid userId, Guid channelId, Guid viewerId, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (_runs is null || _streams is null)
            return NotImplemented<LiveTimeshiftView>();
        if (await OwnStateAsync(userId, channelId, viewerId, cancellationToken).ConfigureAwait(false) is not { } state)
            return SessionNotFound<LiveTimeshiftView>();
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (transitions.FindByViewer(viewerId) is not { } sessionId || registry.Find(sessionId) is not { } session || state.Profile is not { } profile)
                return SessionNotFound<LiveTimeshiftView>();
            var current = state.Current;
            var entered = await EnterTranscodeAsync(state, session, at, cancellationToken).ConfigureAwait(false);
            if (!entered.Succeeded)
                return LiveTvResult<LiveTimeshiftView>.Fail(entered.Status, entered.Code!, entered.Message!);
            var started = await _streams.StartShiftAsync(channelId, viewerId, at, cancellationToken).ConfigureAwait(false);
            if (started.Value is not { } shift)
            {
                if (entered.Value && current is not null)
                    await RestoreLiveAsync(state, session, current, profile, cancellationToken).ConfigureAwait(false);
                else
                    await sessions.SetModeAsync(new LiveSessionMode(viewerId, PlaybackMode.Live), cancellationToken).ConfigureAwait(false);
                return LiveTvResult<LiveTimeshiftView>.Fail(started.Status, started.Code!, started.Message ?? "The timeshift stream could not start.");
            }
            _runs.Leave(channelId, profile, viewerId);
            var url = LivePaths.ShiftPlaylist(channelId, signer.SignViewer(viewerId, userId), shift.Rev);
            return LiveTvResult<LiveTimeshiftView>.Ok(new LiveTimeshiftView(url, shift.Rev, shift.StartsAt));
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>
    /// Back to live: join the run (429 <c>livetv.capacity</c> keeps the viewer in its timeshift stream), stop the timeshift
    /// stream, mode <c>Live</c>. The viewer counts as joining until the mode change returned (<see cref="LiveSessions.IsJoining"/>).
    /// </summary>
    public async Task<LiveTvResult<bool>> StopTimeshiftAsync(Guid userId, Guid channelId, Guid viewerId, CancellationToken cancellationToken)
    {
        if (_runs is null || _streams is null)
            return NotImplemented<bool>();
        if (await OwnStateAsync(userId, channelId, viewerId, cancellationToken).ConfigureAwait(false) is not { } state)
            return SessionNotFound<bool>();
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (transitions.FindByViewer(viewerId) is null || state.Profile is not { } profile)
                return SessionNotFound<bool>();
            state.Joining = true;
            try
            {
                var joined = await _runs.JoinAsync(channelId, profile, viewerId, cancellationToken).ConfigureAwait(false);
                if (!joined.Succeeded)
                    return LiveTvResult<bool>.Fail(joined.Status, joined.Code!, joined.Message ?? "The channel run cannot start.");
                await _streams.StopShiftAsync(viewerId, cancellationToken).ConfigureAwait(false);
                var live = await sessions.SetModeAsync(new LiveSessionMode(viewerId, PlaybackMode.Live), cancellationToken).ConfigureAwait(false);
                return live.Value is null ? FromPlayback<bool>(live.Failure!) : LiveTvResult<bool>.Ok(true);
            }
            finally
            {
                state.Joining = false;
            }
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>Ends the viewer's open session <c>Stopped</c> and leaves the run; an already ended viewer of this user passes.</summary>
    public async Task<LiveTvResult<bool>> LeaveAsync(Guid userId, Guid channelId, Guid viewerId, CancellationToken cancellationToken)
    {
        if (await OwnStateAsync(userId, channelId, viewerId, cancellationToken).ConfigureAwait(false) is not { } state)
            return SessionNotFound<bool>();
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (transitions.FindByViewer(viewerId) is { } sessionId)
            {
                var stopped = await registry.StopAsync(sessionId, userId, isAdmin: false, cancellationToken).ConfigureAwait(false);
                if (stopped.Value is null)
                    return FromPlayback<bool>(stopped.Failure!);
            }
            if (state.Profile is { } profile)
                _runs?.Leave(channelId, profile, viewerId);
            return LiveTvResult<bool>.Ok(true);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task<LiveTvResult<bool>> EnterTranscodeAsync(LiveViewerState state, ActiveSession session, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (state.Current is not { } current || at > time.GetUtcNow())
            return NotFound();
        LiveProgram? program;
        Guid? versionId = null;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            program = await LivePrograms.AtAsync(db, state.ChannelId, at, cancellationToken).ConfigureAwait(false);
            if (program is not null && program.Id != current.Id)
                versionId = await LivePrograms.VersionOfAsync(db, program, cancellationToken).ConfigureAwait(false);
        }
        if (program is null)
            return NotFound();
        var (maxStreams, maxTranscodes, _) = await sessions.LimitsAsync(state.UserId, cancellationToken).ConfigureAwait(false);
        if (program.Id == current.Id)
        {
            var changed = await sessions.SetModeAsync(new LiveSessionMode(state.ViewerId, PlaybackMode.Transcode, maxTranscodes), cancellationToken)
                .ConfigureAwait(false);
            return changed.Value is null ? FromPlayback<bool>(changed.Failure!) : LiveTvResult<bool>.Ok(false);
        }
        if (state.LastContent is not { } last || at < last.StartsAt || program.StartsAt >= current.StartsAt
            || program.ItemId is not { } itemId || versionId is not { } version)
            return NotFound();
        var decision = session.Decision with { Mode = PlaybackMode.Transcode };
        var opened = await transitions.OpenAsync(new SessionOpen(
                new PlaybackStart(state.UserId, session.DeviceId, itemId, version, decision, session.IsRemote, program.PositionAt(at), null,
                    maxStreams, maxTranscodes),
                PlaybackSessionRole.Live, SessionReplacement.Device, state.ChannelId, state.ViewerId), cancellationToken)
            .ConfigureAwait(false);
        if (opened.Value is not { } started)
            return FromPlayback<bool>(opened.Failure!);
        state.Current = program;
        state.LastSessionId = started.SessionId;
        return LiveTvResult<bool>.Ok(true);
    }

    /// <summary>
    /// A timeshift into an earlier program that could not start: the viewer gets a live session at the current program
    /// again (item position of now, policy <c>Device</c>, which replaces the session of the earlier program) and the run.
    /// </summary>
    private async Task RestoreLiveAsync(LiveViewerState state, ActiveSession live, LiveProgram current, string profile, CancellationToken cancellationToken)
    {
        if (current.ItemId is not { } itemId)
            return;
        Guid? versionId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            versionId = await LivePrograms.VersionOfAsync(db, current, cancellationToken).ConfigureAwait(false);
        if (versionId is not { } version)
            return;
        var (maxStreams, maxTranscodes, _) = await sessions.LimitsAsync(state.UserId, cancellationToken).ConfigureAwait(false);
        var opened = await transitions.OpenAsync(new SessionOpen(
                new PlaybackStart(state.UserId, live.DeviceId, itemId, version, live.Decision, live.IsRemote, current.PositionAt(time.GetUtcNow()), null,
                    maxStreams, maxTranscodes),
                PlaybackSessionRole.Live, SessionReplacement.Device, state.ChannelId, state.ViewerId), cancellationToken)
            .ConfigureAwait(false);
        if (opened.Value is { } restored)
        {
            state.Current = current;
            state.LastSessionId = restored.SessionId;
        }
        await _runs!.JoinAsync(state.ChannelId, profile, state.ViewerId, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<LiveViewerState?> OwnStateAsync(Guid userId, Guid channelId, Guid viewerId, CancellationToken cancellationToken) =>
        await sessions.StateAsync(viewerId, cancellationToken).ConfigureAwait(false) is { } state && state.UserId == userId && state.ChannelId == channelId
            ? state
            : null;

    private static LiveTvResult<bool> NotFound() =>
        LiveTvResult<bool>.Fail(404, LiveStreamCodes.NotFound, "The time lies outside the current and the last content program.");

    private static LiveTvResult<T> SessionNotFound<T>() => LiveTvResult<T>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");

    private static LiveTvResult<T> NotImplemented<T>() =>
        LiveTvResult<T>.Fail(501, LiveStreamCodes.NotImplemented, "Live HLS channel runs are not available yet.");

    private static LiveTvResult<T> FromPlayback<T>(PlaybackFailure failure) => LiveTvResult<T>.Fail(failure.Status, failure.Code, failure.Message);
}
