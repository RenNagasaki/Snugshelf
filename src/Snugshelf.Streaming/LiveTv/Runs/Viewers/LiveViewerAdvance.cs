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
/// </summary>
public sealed partial class LiveViewerAdvance(
    IDbContextFactory<SnugshelfDbContext> contexts,
    LiveSessions sessions,
    ISessionTransitions transitions,
    IActiveSessions active,
    ILogger<LiveViewerAdvance> logger)
{
    public async Task AfterSegmentAsync(Guid viewerId, DateTimeOffset firstFragmentAt, CancellationToken cancellationToken)
    {
        try
        {
            if (await sessions.StateAsync(viewerId, cancellationToken).ConfigureAwait(false) is not { } state)
                return;
            await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await AdvanceAsync(state, firstFragmentAt, cancellationToken).ConfigureAwait(false);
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

    private async Task AdvanceAsync(LiveViewerState state, DateTimeOffset at, CancellationToken cancellationToken)
    {
        if (state.Current is not { } current || transitions.FindByViewer(state.ViewerId) is not { } sessionId)
            return;
        LiveProgram? next;
        Guid? versionId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            next = await LivePrograms.AtAsync(db, state.ChannelId, at, cancellationToken).ConfigureAwait(false);
            if (next is null || next.StartsAt <= current.StartsAt || next.ItemId is null)
                return;
            versionId = await LivePrograms.VersionOfAsync(db, next, cancellationToken).ConfigureAwait(false);
        }
        if (versionId is not { } version)
        {
            LogNoVersion(logger, state.ViewerId, next.Id);
            return;
        }
        var leaving = active.Find(sessionId);
        var advanced = await sessions.AdvanceAsync(new LiveSessionAdvance(state.ViewerId, next.ItemId!.Value, version, next.PositionAt(at)),
            cancellationToken).ConfigureAwait(false);
        if (advanced.Value is null)
        {
            LogAdvanceRefused(logger, state.ViewerId, next.Id, advanced.Failure!.Code);
            return;
        }
        if (current.Role == ProgramRole.Content)
        {
            state.LastContent = current;
            state.LastContentSessionId = sessionId;
            state.LastContentVersionId = leaving?.MediaVersionId;
        }
        state.Current = next;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live viewer {ViewerId} could not advance at a program boundary")]
    private static partial void LogAdvanceFailed(ILogger logger, Exception exception, Guid viewerId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live viewer {ViewerId} stays: program {ProgramId} has no playable version")]
    private static partial void LogNoVersion(ILogger logger, Guid viewerId, long programId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live viewer {ViewerId} stays: advance to program {ProgramId} refused ({Code})")]
    private static partial void LogAdvanceRefused(ILogger logger, Guid viewerId, long programId, string code);
}
