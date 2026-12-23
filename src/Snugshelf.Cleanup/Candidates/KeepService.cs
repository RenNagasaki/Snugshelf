using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Cleanup;
using Snugshelf.Data.Items;

namespace Snugshelf.Cleanup.Candidates;

/// <summary>Ausgang von <see cref="KeepService"/>; der Endpunkt übersetzt in Status und Code.</summary>
public enum KeepOutcome
{
    Ok,

    /// <summary>404 <c>item.not_found</c>: Item fehlt oder ist für den User unsichtbar.</summary>
    ItemNotFound,

    /// <summary>404 <c>keep.not_found</c>.</summary>
    KeepNotFound,

    /// <summary>403 <c>keep.admin_only</c>.</summary>
    AdminOnly,

    /// <summary>409 <c>keep.quota_exceeded</c>.</summary>
    QuotaExceeded,

    /// <summary>400 <c>request.invalid</c> (Notiz zu lang, Ablauf in der Vergangenheit).</summary>
    Invalid,
}

/// <summary>The outcome of <see cref="KeepService"/>; <see cref="Text"/> is the server text of a failure that says more than the code's default (D173).</summary>
public sealed record KeepResult(KeepOutcome Outcome, KeepMarkView? Mark = null, ProblemText? Text = null);

/// <summary>
/// Behalten-Markierungen setzen und entfernen (DELETION_RULES §Ausnahmen, D106 (4), Plan <c>m4-candidates</c>). Nur auf
/// sichtbare Items (<c>VisibleItemsFor</c>), je User eine Markierung (Upsert von Notiz und Ablauf), höchstens ein Admin-Schutz
/// (<c>Locked</c>) je Item. Kontingent <c>User.MaxKeepMarks</c> zählt aktive Markierungen ohne <c>Locked</c> (leer/0 = unbegrenzt).
/// <para>
/// Serialisiert ohne Raw SQL (Review M-1, D26 eine Instanz): Singleton mit einer Semaphore je User (bzw. je Item für den
/// Admin-Schutz) um Zählen und Anlegen; den Rest fangen die partiellen Unique-Indexe, dann ein zweiter Versuch mit frischem
/// Kontext. Ein gleichzeitiger Lauf (Kandidat <c>Version</c>) → ebenfalls einmal neu (M-2). Wirkung auf Kandidaten über
/// <see cref="ICleanupCandidates.KeepAsync"/> (Item, Vorfahren, Nachkommen), Lösch-Audit <c>Kept</c>/<c>KeepRemoved</c>.
/// </para>
/// </summary>
public sealed class KeepService(IDbContextFactory<SnugshelfDbContext> contexts, ICleanupCandidates candidates, IEventBus events, TimeProvider time)
{
    private const int Attempts = 2;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public async Task<KeepResult> KeepAsync(ItemViewer viewer, Guid itemId, KeepRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(request);
        var locked = request.Locked == true;
        if (locked && !viewer.IsAdmin)
            return new KeepResult(KeepOutcome.AdminOnly);
        if (request.Reason is { Length: > KeepMark.MaxReasonLength })
            return new KeepResult(KeepOutcome.Invalid, Text: ProblemText.Of("problems.request.invalid.keep_reason_length", ("max", KeepMark.MaxReasonLength)));
        if (request.ExpiresAt is { } expires && expires <= time.GetUtcNow())
            return new KeepResult(KeepOutcome.Invalid, Text: ProblemText.Of("problems.request.invalid.keep_expiry_past"));

        var gate = _gates.GetOrAdd(locked ? "locked:" + itemId.ToString("D") : "user:" + viewer.UserId.ToString("D"), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await KeepOnceAsync(viewer, itemId, request, locked, cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException) when (attempt < Attempts)
                {
                    // Unique-Index (zweiter Admin-Schutz, gleichzeitiges Anlegen) oder Version eines Kandidaten: frisch nachlesen.
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<KeepResult> UnkeepAsync(ItemViewer viewer, Guid itemId, bool locked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (locked && !viewer.IsAdmin)
            return new KeepResult(KeepOutcome.AdminOnly);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.VisibleItemsFor(viewer).AnyAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false))
            return new KeepResult(KeepOutcome.ItemNotFound);
        var userId = viewer.UserId;
        var mark = locked
            ? await db.KeepMarks.SingleOrDefaultAsync(m => m.ItemId == itemId && m.Locked, cancellationToken).ConfigureAwait(false)
            : await db.KeepMarks.SingleOrDefaultAsync(m => m.ItemId == itemId && m.UserId == userId && !m.Locked, cancellationToken).ConfigureAwait(false);
        if (mark is null)
            return new KeepResult(KeepOutcome.KeepNotFound, Text: locked ? ProblemText.Of("problems.keep.not_found.admin_lock") : null);
        db.KeepMarks.Remove(mark);
        CleanupAudit.Add(db, CleanupAuditAction.KeepRemoved, itemId, null, null, userId, now, Detail(mark));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        events.Publish(new ItemStateChangedEvent(userId, [itemId]));
        return new KeepResult(KeepOutcome.Ok);
    }

    private async Task<KeepResult> KeepOnceAsync(ItemViewer viewer, Guid itemId, KeepRequest request, bool locked, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var userId = viewer.UserId;
        CandidateChange change;
        KeepMarkView view;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var title = await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => i.Title).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (title is null)
                return new KeepResult(KeepOutcome.ItemNotFound);
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var mark = locked
                ? await db.KeepMarks.SingleOrDefaultAsync(m => m.ItemId == itemId && m.Locked, cancellationToken).ConfigureAwait(false)
                : await db.KeepMarks.SingleOrDefaultAsync(m => m.ItemId == itemId && m.UserId == userId && !m.Locked, cancellationToken).ConfigureAwait(false);
            if (mark is null)
            {
                if (!locked && await QuotaReachedAsync(db, userId, null, now, cancellationToken).ConfigureAwait(false) is { } max)
                    return QuotaExceeded(max);
                mark = new KeepMark { ItemId = itemId, UserId = userId, Locked = locked, Reason = request.Reason, ExpiresAt = request.ExpiresAt, CreatedAt = now };
                db.KeepMarks.Add(mark);
                CleanupAudit.Add(db, CleanupAuditAction.KeepAdded, itemId, null, null, userId, now, Detail(mark));
            }
            else if (!locked || mark.UserId == userId)
            {
                // Eine abgelaufene eigene Markierung wird wieder aktiv und zählt dann wieder zum Kontingent.
                var expired = mark.ExpiresAt is { } old && old <= now;
                if (!locked && expired && await QuotaReachedAsync(db, userId, mark.Id, now, cancellationToken).ConfigureAwait(false) is { } max)
                    return QuotaExceeded(max);
                mark.Reason = request.Reason;
                mark.ExpiresAt = request.ExpiresAt;
            }
            // Ein zweiter Admin auf ein geschütztes Item: derselbe Eintrag, kein zweiter, unverändert.
            change = await candidates.KeepAsync(db, [itemId], userId, now, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            var owner = mark.UserId == userId ? null : await db.Users.Where(u => u.Id == mark.UserId).Select(u => u.Name).SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            view = new KeepMarkView(mark.Id, itemId, title, mark.UserId, owner, mark.Locked, mark.UserId == userId ? mark.Reason : null, mark.ExpiresAt, mark.CreatedAt);
        }
        change.Committed();
        events.Publish(new ItemStateChangedEvent(userId, [itemId]));
        return new KeepResult(KeepOutcome.Ok, view);
    }

    /// <summary>
    /// Aktive Markierungen ohne <c>Locked</c> (ohne <paramref name="except"/>) erreichen <c>MaxKeepMarks</c>? Leer/0 = unbegrenzt.
    /// Returns the reached quota, <c>null</c> while there is room.
    /// </summary>
    private static async Task<int?> QuotaReachedAsync(SnugshelfDbContext db, Guid userId, Guid? except, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var max = await db.Users.Where(u => u.Id == userId).Select(u => u.MaxKeepMarks).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (max is not > 0)
            return null;
        var count = await db.KeepMarks.CountAsync(m => m.UserId == userId && !m.Locked && (m.ExpiresAt == null || m.ExpiresAt > now) && m.Id != except,
            cancellationToken).ConfigureAwait(false);
        return count >= max ? max : null;
    }

    private static KeepResult QuotaExceeded(int max) =>
        new(KeepOutcome.QuotaExceeded, Text: ProblemText.Of("problems.keep.quota_exceeded.max", ("max", max)));

    private static JsonObject Detail(KeepMark mark) => new() { ["keepMarkId"] = mark.Id.ToString("D"), ["itemId"] = mark.ItemId.ToString("D") };
}
