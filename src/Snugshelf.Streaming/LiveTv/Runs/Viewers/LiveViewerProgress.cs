using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// <c>POST /live/{channelId}/viewers/{viewerId}/progress</c> (work package Scope 5, plan D-6): <c>at</c> is the program
/// date-time on screen, mapped to program and item position (<c>InPoint + (at - StartsAt)</c>, clamped to the program).
/// <list type="bullet">
/// <item>At the viewer's current program, a content program: <see cref="ISessionRegistry.ReportProgressAsync"/>, then every
/// <see cref="IPlaybackProgressSink"/> like <c>ProgressEndpoints</c>.</item>
/// <item>At the last content program (segments run ahead of the screen, possibly over fillers): only the sinks, with
/// that program's ended session, so the end of an item still counts; the register is not touched.</item>
/// <item>At a filler or anything older: no report and no write.</item>
/// </list>
/// Every report counts as viewer activity (<see cref="ILiveStreams.Touch"/>). The answer is the current session's view,
/// or the viewer's last session (ended, with its reason); a viewer of another user or channel is 404.
/// </summary>
public sealed class LiveViewerProgress(
    IDbContextFactory<SnugshelfDbContext> contexts,
    LiveSessions sessions,
    ISessionTransitions transitions,
    ISessionRegistry registry,
    IEnumerable<IPlaybackProgressSink> sinks,
    IEnumerable<ILiveStreams> streams)
{
    private readonly IReadOnlyList<IPlaybackProgressSink> _sinks = [.. sinks];

    private readonly ILiveStreams? _streams = streams.LastOrDefault();

    public async Task<PlaybackResult<SessionView>> ReportAsync(Guid userId, Guid channelId, Guid viewerId, DateTimeOffset at, bool paused,
        CancellationToken cancellationToken)
    {
        if (await sessions.StateAsync(viewerId, cancellationToken).ConfigureAwait(false) is not { } state
            || state.UserId != userId || state.ChannelId != channelId)
            return PlaybackResult<SessionView>.Fail(404, PlaybackErrors.SessionNotFound, "Session not found.");
        _streams?.Touch(viewerId);
        await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var open = transitions.FindByViewer(viewerId);
            LiveProgram? program;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
                program = await LivePrograms.AtAsync(db, channelId, at, cancellationToken).ConfigureAwait(false);
            return await ApplyAsync(state, open, program, at, paused, cancellationToken).ConfigureAwait(false)
                ?? await sessions.ViewAsync(state.View(open), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>
    /// The write of a progress at <paramref name="at"/> on <paramref name="program"/> (the program covering it), under the
    /// viewer's lock: the register's answer at the current content program, else <c>null</c> (sinks only at the last
    /// content program, nothing otherwise). Also the server-derived progress of IPTV viewers (<see cref="LiveViewerAdvance"/>).
    /// </summary>
    internal async Task<PlaybackResult<SessionView>?> ApplyAsync(LiveViewerState state, Guid? open, LiveProgram? program, DateTimeOffset at,
        bool paused, CancellationToken cancellationToken)
    {
        if (program is not { Role: ProgramRole.Content, ItemId: { } itemId })
            return null;
        var position = program.PositionAt(at);
        if (open is { } sessionId && state.Current?.Id == program.Id)
        {
            var reported = await registry.ReportProgressAsync(sessionId, state.UserId, position, paused, cancellationToken).ConfigureAwait(false);
            if (reported.Value is { State: not SessionState.Ended })
                await NotifyAsync(new PlaybackProgress(sessionId, state.UserId, itemId, registry.Find(sessionId)?.MediaVersionId, position, paused, Stopped: false),
                    cancellationToken).ConfigureAwait(false);
            return reported;
        }
        if (state.LastContent?.Id == program.Id)
            await NotifyEndedAsync(state, position, paused, cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>Sinks only: a progress of the last content program with its ended session.</summary>
    internal Task NotifyEndedAsync(LiveViewerState state, long position, bool paused, CancellationToken cancellationToken) =>
        state is { LastContent.ItemId: { } itemId, LastContentSessionId: { } endedId }
            ? NotifyAsync(new PlaybackProgress(endedId, state.UserId, itemId, state.LastContentVersionId, position, paused, Stopped: false), cancellationToken)
            : Task.CompletedTask;

    private async Task NotifyAsync(PlaybackProgress progress, CancellationToken cancellationToken)
    {
        foreach (var sink in _sinks)
            await sink.OnProgressAsync(progress, cancellationToken).ConfigureAwait(false);
    }
}
