using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Boundary advance of a live viewer (work package Scope 5, plan D-5), called after a segment answered 200: the program
/// covering the segment's first fragment; when it starts later than the viewer's current program and has an item, the
/// session advances directly to it (programs skipped over get no session) at the item position of that fragment. A
/// program without item, the same or an earlier program change nothing. The program left behind becomes the last content
/// program when it is a content program. Runs under the viewer's lock; a failure is logged and never fails the segment.
/// <para>
/// IPTV viewers only (work package <c>m6-iptv</c> decision 2): after an advance whose left program is a content program,
/// the sinks get that program's ended session at <c>left.PositionAt(min(left.EndsAt, now))</c> and the throttle restarts;
/// otherwise, at most once per <see cref="ServerProgressInterval"/> on the schedule clock, a progress at
/// <c>min(first fragment, now)</c>, not paused, through <see cref="LiveViewerProgress"/> like a reported one.
/// </para>
/// </summary>
public sealed partial class LiveViewerAdvance(
    IDbContextFactory<SnugshelfDbContext> contexts,
    LiveSessions sessions,
    ISessionTransitions transitions,
    IActiveSessions active,
    LiveViewerProgress progress,
    TimeProvider time,
    ILogger<LiveViewerAdvance> logger)
{
    public static readonly TimeSpan ServerProgressInterval = TimeSpan.FromSeconds(10);

    public async Task AfterSegmentAsync(Guid viewerId, DateTimeOffset firstFragmentAt, CancellationToken cancellationToken)
    {
        try
        {
            if (await sessions.StateAsync(viewerId, cancellationToken).ConfigureAwait(false) is not { } state)
                return;
            await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var outcome = Advanced.Nothing;
                try
                {
                    outcome = await AdvanceAsync(state, firstFragmentAt, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    LogAdvanceFailed(logger, e, viewerId);
                }
                if (state.Iptv)
                    await ServerProgressAsync(state, firstFragmentAt, outcome, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                state.Gate.Release();
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogAdvanceFailed(logger, e, viewerId);
        }
    }

    private async Task ServerProgressAsync(LiveViewerState state, DateTimeOffset firstFragmentAt, Advanced outcome, CancellationToken cancellationToken)
    {
        try
        {
            var now = time.GetUtcNow();
            if (outcome.Left is { Role: ProgramRole.Content } left)
            {
                state.LastServerProgressAt = now;
                await progress.NotifyEndedAsync(state, left.PositionAt(left.EndsAt < now ? left.EndsAt : now), paused: false, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            if (state.LastServerProgressAt is { } last && now - last < ServerProgressInterval)
                return;
            state.LastServerProgressAt = now;
            var at = firstFragmentAt < now ? firstFragmentAt : now;
            var program = outcome.LookedUp && at == firstFragmentAt ? outcome.AtFragment : await ProgramAtAsync(state.ChannelId, at, cancellationToken).ConfigureAwait(false);
            await progress.ApplyAsync(state, transitions.FindByViewer(state.ViewerId), program, at, paused: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogServerProgressFailed(logger, e, state.ViewerId);
        }
    }

    private async Task<LiveProgram?> ProgramAtAsync(Guid channelId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await LivePrograms.AtAsync(db, channelId, at, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Advanced> AdvanceAsync(LiveViewerState state, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (state.Current is not { } current || transitions.FindByViewer(state.ViewerId) is not { } sessionId)
            return Advanced.Nothing;
        LiveProgram? next;
        Guid? versionId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            next = await LivePrograms.AtAsync(db, state.ChannelId, at, cancellationToken).ConfigureAwait(false);
            if (next is null || next.StartsAt <= current.StartsAt || next.ItemId is null)
                return new Advanced(true, next, null);
            versionId = await LivePrograms.VersionOfAsync(db, next, cancellationToken).ConfigureAwait(false);
        }
        if (versionId is not { } version)
        {
            LogNoVersion(logger, state.ViewerId, next.Id);
            return new Advanced(true, next, null);
        }
        var leaving = active.Find(sessionId);
        var advanced = await sessions.AdvanceAsync(new LiveSessionAdvance(state.ViewerId, next.ItemId!.Value, version, next.PositionAt(at)),
            cancellationToken).ConfigureAwait(false);
        if (advanced.Value is null)
        {
            LogAdvanceRefused(logger, state.ViewerId, next.Id, advanced.Failure!.Code);
            return new Advanced(true, next, null);
        }
        if (current.Role == ProgramRole.Content)
        {
            state.LastContent = current;
            state.LastContentSessionId = sessionId;
            state.LastContentVersionId = leaving?.MediaVersionId;
        }
        state.Current = next;
        return new Advanced(true, next, current);
    }

    /// <summary>What an advance saw: the program at the fragment when it was looked up, and the program left behind.</summary>
    private sealed record Advanced(bool LookedUp, LiveProgram? AtFragment, LiveProgram? Left)
    {
        public static readonly Advanced Nothing = new(false, null, null);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live viewer {ViewerId} could not advance at a program boundary")]
    private static partial void LogAdvanceFailed(ILogger logger, Exception exception, Guid viewerId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live viewer {ViewerId} could not write its server-derived progress")]
    private static partial void LogServerProgressFailed(ILogger logger, Exception exception, Guid viewerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live viewer {ViewerId} stays: program {ProgramId} has no playable version")]
    private static partial void LogNoVersion(ILogger logger, Guid viewerId, long programId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live viewer {ViewerId} stays: advance to program {ProgramId} refused ({Code})")]
    private static partial void LogAdvanceRefused(ILogger logger, Guid viewerId, long programId, string code);
}
