using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Data.Playback;

/// <summary>Ergebnis von <see cref="PlaybackSessionStore.StartAsync"/>: die gespeicherte Session und was sie ersetzt hat.</summary>
public sealed record StoredStart(PlaybackSession Session, IReadOnlyList<Guid> Replaced, PlaybackSessionChangeKind Kind);

/// <summary>
/// DB-Teil des Session-Registers (D30, D81 H-4), damit Durchstich und <c>m3-sessions</c> dieselben Schreibwege haben.
/// <list type="bullet">
/// <item>Neue Session: in einer Transaktion erst <c>UPDATE … SET EndedAt, EndReason=Replaced WHERE DeviceId = d AND
/// EndedAt IS NULL</c>, dann <c>INSERT</c>. Scheitert das am partiellen Unique-Index (zweiter Start desselben Devices
/// gleichzeitig), wird einmal wiederholt, danach 409 <see cref="PlaybackErrors.SessionConflict"/>.</item>
/// <item>Mit <c>sessionId</c>: dieselbe Session bekommt Entscheidung und Version neu, nur offen, derselbe User, dasselbe
/// Device und dasselbe Item, sonst 409 <see cref="PlaybackErrors.SessionNotReplaceable"/>.</item>
/// </list>
/// Limits prüft das Register vorher unter seiner Sperre je User.
/// </summary>
public sealed class PlaybackSessionStore(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public async Task<PlaybackResult<StoredStart>> StartAsync(PlaybackStart start, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (start.SessionId is { } sessionId)
            return await ReplaceDecisionAsync(sessionId, start, cancellationToken).ConfigureAwait(false);

        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
            try
            {
                var replaced = await db.PlaybackSessions.Where(s => s.DeviceId == start.DeviceId && s.EndedAt == null)
                    .Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (replaced.Count > 0)
                {
                    await db.PlaybackSessions.Where(s => replaced.Contains(s.Id) && s.EndedAt == null).ExecuteUpdateAsync(u => u
                        .SetProperty(s => s.EndedAt, now)
                        .SetProperty(s => s.EndReason, SessionEndReason.Replaced)
                        .SetProperty(s => s.Version, s => s.Version + 1), cancellationToken).ConfigureAwait(false);
                }
                var session = new PlaybackSession
                {
                    UserId = start.UserId,
                    DeviceId = start.DeviceId,
                    ItemId = start.ItemId,
                    MediaVersionId = start.MediaVersionId,
                    Mode = start.Decision.Mode,
                    Decision = PlaybackJson.Serialize(start.Decision),
                    IsRemote = start.IsRemote,
                    PositionTicks = Math.Max(0, start.PositionTicks ?? 0),
                    StartedAt = now,
                    LastStreamedAt = now,
                };
                db.PlaybackSessions.Add(session);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return PlaybackResult<StoredStart>.Ok(new StoredStart(session, replaced,
                    replaced.Count > 0 ? PlaybackSessionChangeKind.Replaced : PlaybackSessionChangeKind.Started));
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Indexverletzung durch einen gleichzeitigen Start desselben Devices: einmal neu lesen und wiederholen.
            }
            catch (DbUpdateException)
            {
                return PlaybackResult<StoredStart>.Fail(409, PlaybackErrors.SessionConflict,
                    "Another playback started on this device at the same time. Try again.");
            }
        }
    }

    /// <summary>
    /// Offene Sessions für den Start (Platz 11, D32). Sessions mit <c>LastStreamedAt</c> vor <paramref name="idleBefore"/>
    /// schließt es vorher mit <see cref="SessionEndReason.Timeout"/> (<c>EndedAt = LastStreamedAt</c>, M-2).
    /// </summary>
    public async Task<IReadOnlyList<PlaybackSession>> LoadOpenAsync(DateTimeOffset idleBefore, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var cutoff = SnugshelfDbContext.TruncateToMicroseconds(idleBefore);
        await CloseTimedOut(db.PlaybackSessions.Where(s => s.EndedAt == null && s.LastStreamedAt < cutoff), cancellationToken).ConfigureAwait(false);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.EndedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Beendete Sessions mit <c>EndedAt</c> ab <paramref name="since"/>, damit ihr Grund nach einem Neustart abfragbar bleibt (M-6).</summary>
    public async Task<IReadOnlyList<PlaybackSession>> LoadEndedAsync(DateTimeOffset since, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var cutoff = SnugshelfDbContext.TruncateToMicroseconds(since);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.EndedAt != null && s.EndedAt >= cutoff)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Schließt eine Session bedingt (<c>WHERE EndedAt IS NULL</c>, der erste Grund gewinnt). <c>true</c>, wenn dieser Aufruf
    /// sie schloss. <see cref="SessionEndReason.Timeout"/> setzt <c>EndedAt = LastStreamedAt</c> (M-2), alle anderen jetzt.
    /// </summary>
    public async Task<bool> CloseAsync(Guid sessionId, SessionEndReason reason, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var open = db.PlaybackSessions.Where(s => s.Id == sessionId && s.EndedAt == null);
        if (reason == SessionEndReason.Timeout)
            return await CloseTimedOut(open, cancellationToken).ConfigureAwait(false) > 0;
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        return await open.ExecuteUpdateAsync(u => u
            .SetProperty(s => s.EndedAt, now)
            .SetProperty(s => s.EndReason, reason)
            .SetProperty(s => s.Version, s => s.Version + 1), cancellationToken).ConfigureAwait(false) > 0;
    }

    /// <summary>Grund des Endes einer Session laut DB, <c>null</c> wenn offen oder unbekannt (nach einem verlorenen bedingten Schließen).</summary>
    public async Task<SessionEndReason?> EndReasonOfAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.PlaybackSessions.AsNoTracking().Where(s => s.Id == sessionId && s.EndedAt != null)
            .Select(s => s.EndReason).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Task<int> CloseTimedOut(IQueryable<PlaybackSession> open, CancellationToken cancellationToken) =>
        open.ExecuteUpdateAsync(u => u
            .SetProperty(s => s.EndedAt, s => (DateTimeOffset?)s.LastStreamedAt)
            .SetProperty(s => s.EndReason, SessionEndReason.Timeout)
            .SetProperty(s => s.Version, s => s.Version + 1), cancellationToken);

    private async Task<PlaybackResult<StoredStart>> ReplaceDecisionAsync(Guid sessionId, PlaybackStart start, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var session = await db.PlaybackSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || session.EndedAt is not null || session.UserId != start.UserId || session.DeviceId != start.DeviceId
            || session.ItemId != start.ItemId)
        {
            return PlaybackResult<StoredStart>.Fail(409, PlaybackErrors.SessionNotReplaceable,
                "This session cannot be changed. Start a new playback without sessionId.");
        }
        session.MediaVersionId = start.MediaVersionId;
        session.Mode = start.Decision.Mode;
        session.Decision = PlaybackJson.Serialize(start.Decision);
        session.IsRemote = start.IsRemote;
        if (start.PositionTicks is { } position)
            session.PositionTicks = Math.Max(0, position);
        session.LastStreamedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Inzwischen beendet oder parallel geändert.
            return PlaybackResult<StoredStart>.Fail(409, PlaybackErrors.SessionNotReplaceable,
                "This session cannot be changed. Start a new playback without sessionId.");
        }
        return PlaybackResult<StoredStart>.Ok(new StoredStart(session, [], PlaybackSessionChangeKind.DecisionChanged));
    }
}
