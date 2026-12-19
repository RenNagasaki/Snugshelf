using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notices;

namespace Snugshelf.Data.Cleanup;

/// <summary>Ergebnis eines Übergangs: Zahl der geänderten Kandidaten und die Events, die erst nach dem Commit gehen.</summary>
public sealed class CandidateChange(IEventBus events) : IAfterCommit
{
    private readonly List<CleanupCandidateChanged> _changed = [];

    public int Count => _changed.Count;

    /// <summary>Treffer, die wegen eines aktiven Kandidaten an einem Vorfahren keinen eigenen bekamen.</summary>
    public int Skipped { get; internal set; }

    /// <summary>Davon neu angelegte Kandidaten (<c>CreateOrMergeAsync</c>), für den Hinweis <c>cleanup.notify_candidates</c>.</summary>
    public int Created { get; internal set; }

    internal void Add(CleanupCandidate candidate) => _changed.Add(new CleanupCandidateChanged(candidate.Id, candidate.ItemId, candidate.LibraryId,
        candidate.State, CleanupCandidateStates.IsActive(candidate.State) && candidate.Action != CleanupAction.NotifyOnly ? candidate.DeleteAt : null));

    public void Committed()
    {
        foreach (var change in _changed)
            events.Publish(change);
    }
}

/// <summary>
/// Einzige Stelle für Zustandsübergänge der Kandidaten (Review B-4, M-10, D106 (4)), damit <c>m4-rules</c>,
/// <c>m4-candidates</c>, <c>m4-actions</c> und <c>m4-arr-delete</c> sie nicht je für sich schreiben. Arbeitet im Kontext
/// und in der Transaktion des Aufrufers und speichert getrackte Änderungen nicht selbst. Übergänge prüfen den
/// Ausgangszustand, das Lösch-Audit entsteht in derselben Transaktion (<see cref="CleanupAudit"/>), die Client-Events
/// nach dem Commit über <see cref="CandidateChange.Committed"/>.
/// </summary>
public interface ICleanupCandidates
{
    /// <summary>
    /// Legt Kandidaten für die Treffer einer scharfen Regel an oder ergänzt vorhandene: längste Schonfrist (ab
    /// <c>CreatedAt</c>, ein späterer Lauf schiebt nichts hinaus), sanfteste Aktion, alle Regeln in
    /// <c>CleanupCandidateRule</c>. Kein Kandidat neben einem aktiven eines Vorfahren (<see cref="CandidateChange.Skipped"/>),
    /// ein neuer verdrängt aktive an Nachkommen (<c>superseded</c>). Versions-Treffer weichen jedem Item-Kandidaten des Items.
    /// </summary>
    Task<CandidateChange> CreateOrMergeAsync(SnugshelfDbContext db, CleanupRule rule, IReadOnlyList<CleanupMatch> matches, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Behalten: <c>Pending</c>-Kandidaten der Items, ihrer Vorfahren und Nachkommen → <c>Kept</c>, Audit <c>Kept</c> mit <paramref name="actorId"/>.</summary>
    Task<CandidateChange> KeepAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, Guid actorId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>Pending</c> → <c>Released</c> mit Grund (<see cref="CleanupReleaseReasons"/>), Audit <c>Released</c>.</summary>
    Task<CandidateChange> ReleaseAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> candidateIds, string reason, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Regel fällt weg (geändert, gelöscht, DryRun): nur ihre Zeile an den Kandidaten, siehe <see cref="CleanupCandidateRelease"/>.</summary>
    Task<CandidateChange> ReleaseForRuleAsync(SnugshelfDbContext db, Guid ruleId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>Pending</c> → <c>Executing</c> für <paramref name="runId"/>. <c>Count</c> 0, wenn er inzwischen nicht mehr <c>Pending</c> war.</summary>
    Task<CandidateChange> BeginExecutingAsync(SnugshelfDbContext db, Guid candidateId, Guid runId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Speichert den nächsten Schritt eines <c>Executing</c>-Kandidaten (idempotent, nie rückwärts).</summary>
    Task AdvanceAsync(SnugshelfDbContext db, Guid candidateId, CleanupStep step, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>Executing</c> → <c>Deleted</c>, Audit nach Aktion (<c>Deleted</c>, <c>Trashed</c>, <c>DeletedViaArr</c>) mit <paramref name="bytes"/>.</summary>
    Task<CandidateChange> CompleteAsync(SnugshelfDbContext db, Guid candidateId, long bytes, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>Executing</c> → <c>Failed</c> mit <paramref name="code"/>, Audit <c>Failed</c>, <c>AdminNotice</c> <c>cleanup.candidate_failed</c>.</summary>
    Task<CandidateChange> FailAsync(SnugshelfDbContext db, Guid candidateId, string code, string message, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Nachlauf eines Restores (D52): jeder <c>Executing</c> → <c>Pending</c>, nur <c>Step</c> zurück, <c>FilesDeleted</c> bleibt.</summary>
    Task<CandidateChange> ResetExecutingAsync(SnugshelfDbContext db, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Eine Regel trifft ihre <c>Pending</c>-Kandidaten unter <paramref name="candidateIds"/> nicht mehr (m4-candidates, Review H-9):
    /// nur die Zeile der Regel fällt weg. Ohne übrige scharfe Regel → <c>Released</c>/<c>rule</c>, sonst die sanfteste Aktion
    /// der übrigen. <c>DeleteAt</c> bleibt (es ist schon die längste Schonfrist); wird die Aktion dadurch härter, gilt sie als
    /// neu angekündigt: <c>DeleteAt</c> frühestens <paramref name="now"/> + längste Schonfrist der übrigen (nie härter ohne Frist).
    /// </summary>
    Task<CandidateChange> DetachRuleAsync(SnugshelfDbContext db, Guid ruleId, IReadOnlyCollection<Guid> candidateIds, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>
    /// <c>Failed</c> → <c>Pending</c> für einen neuen Versuch (Review H-4, R-M3): nur mit wiederholbarem Code
    /// (<see cref="CleanupRetryPolicy"/>), <c>Attempts</c> unter dem Höchstwert, <c>NextAttemptAt</c> erreicht und ohne anderen
    /// aktiven Kandidaten am selben Ziel. <c>Step</c> und <c>FilesDeleted</c> bleiben. <c>Count</c> 0, wenn nicht.
    /// </summary>
    Task<CandidateChange> RetryAsync(SnugshelfDbContext db, Guid candidateId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// <c>Executing</c> → <paramref name="state"/> (<c>Released</c> mit <paramref name="reason"/> oder <c>Kept</c>), wenn die
    /// erneute Prüfung beim Fortsetzen nicht mehr trifft. <c>FilesDeleted</c> und offene <c>ExternalPendingAction</c> bleiben.
    /// </summary>
    Task<CandidateChange> AbortExecutingAsync(SnugshelfDbContext db, Guid candidateId, CleanupCandidateState state, string? reason, DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary><c>Pending</c> → <c>Failed</c> (Plan-Fehler vor den Limits, Re-Review R-H2), sonst wie <see cref="FailAsync"/>.</summary>
    Task<CandidateChange> FailPendingAsync(SnugshelfDbContext db, Guid candidateId, string code, string message, DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>
/// Wiederholen gescheiterter Kandidaten (m4-candidates): höchstens <see cref="MaxAttempts"/> Versuche (<c>Attempts</c> zählt
/// <c>BeginExecutingAsync</c>), der Abstand verdoppelt sich ab einer Stunde. Wiederholbar ist nur, was von selbst vergehen
/// kann (*arr nicht erreichbar); bei <c>cleanup.source_unreachable</c> bleibt der Kandidat ohnehin <c>Pending</c> (R-N7).
/// </summary>
public static class CleanupRetryPolicy
{
    public const int MaxAttempts = 5;

    /// <summary>Abstürze der Aktion (Audit <c>Crashed</c>), nach denen ein <c>Executing</c> → <c>Failed</c> geht (D109).</summary>
    public const int MaxCrashes = 3;

    public static bool IsRetryable(string? code) => code == CleanupErrors.ArrUnavailable;

    /// <summary>Abstand nach dem <paramref name="attempts"/>-ten Versuch: 1 h, 2 h, 4 h, 8 h.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromHours(Math.Pow(2, Math.Clamp(attempts, 1, MaxAttempts) - 1));

    /// <summary>Wann der nächste Versuch frühestens läuft, <c>null</c> = keiner mehr.</summary>
    public static DateTimeOffset? NextAttempt(string code, int attempts, DateTimeOffset now) =>
        IsRetryable(code) && attempts < MaxAttempts ? now + Backoff(attempts) : null;
}

public sealed class CleanupCandidates(IEventBus events) : ICleanupCandidates
{
    public async Task<CandidateChange> CreateOrMergeAsync(SnugshelfDbContext db, CleanupRule rule, IReadOnlyList<CleanupMatch> matches, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(matches);
        var change = new CandidateChange(events);
        if (matches.Count == 0)
            return change;
        var itemIds = matches.Select(m => m.ItemId).Distinct().ToList();
        var tree = await ItemHierarchy.LoadAsync(db, itemIds, cancellationToken).ConfigureAwait(false);
        var all = tree.All.ToList();
        var active = await db.CleanupCandidates
            .Where(c => all.Contains(c.ItemId) && (c.State == CleanupCandidateState.Pending || c.State == CleanupCandidateState.Executing))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var links = await db.CleanupCandidateRules.Where(l => l.RuleId == rule.Id).Select(l => l.CandidateId).ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var linked = links.ToHashSet();

        foreach (var match in matches)
        {
            var itemLevel = active.Where(c => c.MediaVersionId == null && CleanupCandidateStates.IsActive(c.State)).ToList();
            if (itemLevel.Any(c => tree.Ancestors(match.ItemId).Contains(c.ItemId))
                || (match.MediaVersionId is not null && itemLevel.Any(c => c.ItemId == match.ItemId)))
            {
                change.Skipped++;
                continue;
            }
            var existing = active.FirstOrDefault(c => CleanupCandidateStates.IsActive(c.State) && c.ItemId == match.ItemId && c.MediaVersionId == match.MediaVersionId);
            if (existing is null)
            {
                // Ein neuer oberer Kandidat verdrängt aktive Pending-Kandidaten an Nachkommen und an Versionen des Items.
                var lower = active.Where(c => c.State == CleanupCandidateState.Pending
                    && (tree.Descendants(match.ItemId).Contains(c.ItemId) || (match.MediaVersionId is null && c.ItemId == match.ItemId && c.MediaVersionId is not null)))
                    .ToList();
                foreach (var candidate in lower)
                    Release(db, change, candidate, CleanupReleaseReasons.Superseded, now);
                existing = new CleanupCandidate
                {
                    ItemId = match.ItemId, MediaVersionId = match.MediaVersionId, LibraryId = match.LibraryId, DeleteAt = now.AddDays(rule.GraceDays),
                    Action = rule.Action, Bytes = match.Bytes, CreatedAt = now, ChangedAt = now,
                };
                db.CleanupCandidates.Add(existing);
                active.Add(existing);
                change.Created++;
            }
            else
            {
                var due = existing.CreatedAt.AddDays(rule.GraceDays);
                if (due > existing.DeleteAt)
                    existing.DeleteAt = due;
                existing.Action = CleanupActions.Gentlest([existing.Action, rule.Action]);
                existing.Bytes = match.Bytes;
                existing.ChangedAt = now;
            }
            if (linked.Add(existing.Id))
                db.CleanupCandidateRules.Add(new CleanupCandidateRule { CandidateId = existing.Id, RuleId = rule.Id });
            change.Add(existing);
        }
        return change;
    }

    public async Task<CandidateChange> KeepAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, Guid actorId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var change = new CandidateChange(events);
        if (itemIds.Count == 0)
            return change;
        var tree = await ItemHierarchy.LoadAsync(db, itemIds, cancellationToken).ConfigureAwait(false);
        var all = tree.All.ToList();
        var pending = await db.CleanupCandidates.Where(c => all.Contains(c.ItemId) && c.State == CleanupCandidateState.Pending)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var candidate in pending)
        {
            candidate.State = CleanupCandidateState.Kept;
            candidate.ChangedAt = now;
            CleanupAudit.Add(db, CleanupAuditAction.Kept, candidate, actorId, now);
            change.Add(candidate);
        }
        return change;
    }

    public async Task<CandidateChange> ReleaseAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> candidateIds, string reason, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(candidateIds);
        var change = new CandidateChange(events);
        var ids = candidateIds.ToList();
        foreach (var candidate in await db.CleanupCandidates.Where(c => ids.Contains(c.Id) && c.State == CleanupCandidateState.Pending)
                     .ToListAsync(cancellationToken).ConfigureAwait(false))
            Release(db, change, candidate, reason, now);
        return change;
    }

    public async Task<CandidateChange> ReleaseForRuleAsync(SnugshelfDbContext db, Guid ruleId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var change = new CandidateChange(events);
        foreach (var candidate in await CleanupCandidateRelease.ForRulesAsync(db, [ruleId], now, cancellationToken).ConfigureAwait(false))
            change.Add(candidate);
        return change;
    }

    public async Task<CandidateChange> BeginExecutingAsync(SnugshelfDbContext db, Guid candidateId, Guid runId, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var change = new CandidateChange(events);
        var candidate = await db.CleanupCandidates.SingleOrDefaultAsync(c => c.Id == candidateId && c.State == CleanupCandidateState.Pending, cancellationToken)
            .ConfigureAwait(false);
        if (candidate is null)
            return change;
        candidate.State = CleanupCandidateState.Executing;
        candidate.RunId = runId;
        candidate.Attempts++;
        candidate.ChangedAt = now;
        change.Add(candidate);
        return change;
    }

    public async Task AdvanceAsync(SnugshelfDbContext db, Guid candidateId, CleanupStep step, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        if (candidate.State != CleanupCandidateState.Executing)
            throw new InvalidOperationException($"Candidate {candidateId} is {candidate.State}, not Executing.");
        if (CleanupSteps.IsBefore(candidate.Step, step))
        {
            candidate.Step = step;
            candidate.ChangedAt = now;
        }
    }

    public async Task<CandidateChange> CompleteAsync(SnugshelfDbContext db, Guid candidateId, long bytes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var change = new CandidateChange(events);
        var candidate = await Executing(db, candidateId, cancellationToken).ConfigureAwait(false);
        var action = candidate.Action switch
        {
            CleanupAction.DeleteFiles => CleanupAuditAction.Deleted,
            CleanupAction.MoveToTrash => CleanupAuditAction.Trashed,
            CleanupAction.DeleteViaManager => CleanupAuditAction.DeletedViaArr,
            _ => throw new InvalidOperationException($"{candidate.Action} deletes nothing."),
        };
        candidate.State = CleanupCandidateState.Deleted;
        candidate.Step = CleanupStep.Done;
        candidate.Bytes = bytes;
        candidate.LastError = null;
        candidate.ChangedAt = now;
        CleanupAudit.Add(db, action, candidate, null, now, bytes: bytes);
        change.Add(candidate);
        return change;
    }

    public async Task<CandidateChange> FailAsync(SnugshelfDbContext db, Guid candidateId, string code, string message, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var candidate = await Executing(db, candidateId, cancellationToken).ConfigureAwait(false);
        return await FailCoreAsync(db, candidate, code, message, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CandidateChange> FailPendingAsync(SnugshelfDbContext db, Guid candidateId, string code, string message, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        if (candidate.State != CleanupCandidateState.Pending)
            throw new InvalidOperationException($"Candidate {candidateId} is {candidate.State}, not Pending.");
        return await FailCoreAsync(db, candidate, code, message, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CandidateChange> DetachRuleAsync(SnugshelfDbContext db, Guid ruleId, IReadOnlyCollection<Guid> candidateIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(candidateIds);
        var change = new CandidateChange(events);
        if (candidateIds.Count == 0)
            return change;
        var ids = candidateIds.Distinct().ToList();
        var linked = await db.CleanupCandidateRules.Where(l => l.RuleId == ruleId && ids.Contains(l.CandidateId)).Select(l => l.CandidateId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var pending = await db.CleanupCandidates.Where(c => linked.Contains(c.Id) && c.State == CleanupCandidateState.Pending)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (pending.Count == 0)
            return change;
        var pendingIds = pending.Select(c => c.Id).ToList();
        await db.CleanupCandidateRules.Where(l => l.RuleId == ruleId && pendingIds.Contains(l.CandidateId))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var remaining = await (from link in db.CleanupCandidateRules
                               join rule in db.CleanupRules on link.RuleId equals rule.Id
                               where pendingIds.Contains(link.CandidateId) && !rule.DryRun && rule.Enabled
                               select new { link.CandidateId, rule.Action, rule.GraceDays })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var candidate in pending)
        {
            var others = remaining.Where(r => r.CandidateId == candidate.Id).ToList();
            if (others.Count == 0)
            {
                Release(db, change, candidate, CleanupReleaseReasons.Rule, now);
                continue;
            }
            var action = CleanupActions.Gentlest(others.Select(o => o.Action));
            if (CleanupActions.Gentleness(action) > CleanupActions.Gentleness(candidate.Action))
            {
                var announced = now.AddDays(others.Max(o => o.GraceDays));
                if (announced > candidate.DeleteAt)
                    candidate.DeleteAt = announced;
            }
            candidate.Action = action;
            candidate.ChangedAt = now;
            change.Add(candidate);
        }
        return change;
    }

    public async Task<CandidateChange> RetryAsync(SnugshelfDbContext db, Guid candidateId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var change = new CandidateChange(events);
        var candidate = await db.CleanupCandidates.SingleOrDefaultAsync(c => c.Id == candidateId && c.State == CleanupCandidateState.Failed, cancellationToken)
            .ConfigureAwait(false);
        if (candidate is null || !CleanupRetryPolicy.IsRetryable(candidate.LastError) || candidate.Attempts >= CleanupRetryPolicy.MaxAttempts
            || candidate.NextAttemptAt is not { } next || next > now)
            return change;
        var itemId = candidate.ItemId;
        var versionId = candidate.MediaVersionId;
        var occupied = await db.CleanupCandidates.AnyAsync(c => c.Id != candidateId && c.ItemId == itemId && c.MediaVersionId == versionId
            && (c.State == CleanupCandidateState.Pending || c.State == CleanupCandidateState.Executing), cancellationToken).ConfigureAwait(false);
        if (occupied)
            return change;
        candidate.State = CleanupCandidateState.Pending;
        candidate.NextAttemptAt = null;
        candidate.ChangedAt = now;
        change.Add(candidate);
        return change;
    }

    public async Task<CandidateChange> AbortExecutingAsync(SnugshelfDbContext db, Guid candidateId, CleanupCandidateState state, string? reason, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (state is not (CleanupCandidateState.Released or CleanupCandidateState.Kept))
            throw new ArgumentOutOfRangeException(nameof(state), state, "Only Released or Kept.");
        var change = new CandidateChange(events);
        var candidate = await Executing(db, candidateId, cancellationToken).ConfigureAwait(false);
        if (state == CleanupCandidateState.Released)
        {
            Release(db, change, candidate, reason ?? CleanupReleaseReasons.Rule, now);
            return change;
        }
        candidate.State = CleanupCandidateState.Kept;
        candidate.ChangedAt = now;
        CleanupAudit.Add(db, CleanupAuditAction.Kept, candidate, null, now);
        change.Add(candidate);
        return change;
    }

    /// <summary>Gemeinsamer Teil von <see cref="FailAsync"/> und <see cref="FailPendingAsync"/> (R-H2): Zustand, nächster Versuch, Audit, Hinweis.</summary>
    private async Task<CandidateChange> FailCoreAsync(SnugshelfDbContext db, CleanupCandidate candidate, string code, string message, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var change = new CandidateChange(events);
        candidate.State = CleanupCandidateState.Failed;
        candidate.LastError = code;
        candidate.NextAttemptAt = CleanupRetryPolicy.NextAttempt(code, candidate.Attempts, now);
        candidate.ChangedAt = now;
        CleanupAudit.Add(db, CleanupAuditAction.Failed, candidate, null, now, new JsonObject { ["code"] = code });
        await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Error, CleanupErrors.CandidateFailed, "cleanup-candidate:" + candidate.Id.ToString("D"),
            $"Deleting cleanup candidate {candidate.Id} (item {candidate.ItemId}) failed: {code}. {message}", now, cancellationToken).ConfigureAwait(false);
        change.Add(candidate);
        return change;
    }

    public async Task<CandidateChange> ResetExecutingAsync(SnugshelfDbContext db, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var change = new CandidateChange(events);
        foreach (var candidate in await db.CleanupCandidates.Where(c => c.State == CleanupCandidateState.Executing).ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            candidate.State = CleanupCandidateState.Pending;
            candidate.Step = CleanupStep.None;
            candidate.RunId = null;
            candidate.ChangedAt = now;
            change.Add(candidate);
        }
        return change;
    }

    private static void Release(SnugshelfDbContext db, CandidateChange change, CleanupCandidate candidate, string reason, DateTimeOffset now)
    {
        candidate.State = CleanupCandidateState.Released;
        candidate.ReleasedReason = reason;
        candidate.ChangedAt = now;
        CleanupAudit.Add(db, CleanupAuditAction.Released, candidate, null, now, new JsonObject { ["reason"] = reason });
        change.Add(candidate);
    }

    private static async Task<CleanupCandidate> Executing(SnugshelfDbContext db, Guid candidateId, CancellationToken cancellationToken)
    {
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        return candidate.State == CleanupCandidateState.Executing
            ? candidate
            : throw new InvalidOperationException($"Candidate {candidateId} is {candidate.State}, not Executing.");
    }
}

/// <summary>
/// Lösch-Audit (<c>CleanupAuditEntry</c>) im Kontext des Aufrufers, eine Stelle für alle Pläne (Review B-5). <c>Detail</c>
/// ohne Personenbezug außer Pseudonymen (D37), nie die Notiz einer Markierung. Schlüssel je Aktion:
/// Kandidaten-Übergänge <c>action</c> (Aktion des Kandidaten), <c>mediaVersionId</c>, dazu <c>reason</c> (<c>Released</c>)
/// bzw. <c>code</c> (<c>Failed</c>); <c>TrashRestored</c>/<c>TrashPurged</c> <c>trashEntryId</c> und <c>path</c> (<c>Trashed</c> kommt
/// aus <c>CompleteAsync</c> je Kandidat, die Pfade stehen in <c>TrashEntry</c>);
/// <c>Unmonitored</c> <c>arrInstanceId</c> und <c>kind</c>; <c>Crashed</c> <c>error</c> (Typ der Ausnahme); <c>KeepAdded</c>/<c>KeepRemoved</c>/<c>KeepTransferred</c>
/// <c>keepMarkId</c> und <c>itemId</c>, beim Löschen eines Users <c>subject</c> (Pseudonym); umgeschriebene Zeilen eines
/// gelöschten Users <c>actor</c> (Pseudonym).
/// </summary>
public static class CleanupAudit
{
    /// <summary>Übergang eines Kandidaten: Item, Lauf und <c>Detail.action</c> aus dem Kandidaten.</summary>
    public static CleanupAuditEntry Add(SnugshelfDbContext db, CleanupAuditAction action, CleanupCandidate candidate, Guid? actorId, DateTimeOffset now,
        JsonObject? detail = null, long? bytes = null)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        detail ??= [];
        detail["action"] = CleanupActions.StoredName(candidate.Action);
        if (candidate.MediaVersionId is { } version)
            detail["mediaVersionId"] = version.ToString("D");
        return Add(db, action, candidate.ItemId, candidate.Id, candidate.RunId, actorId, now, detail, bytes ?? 0);
    }

    /// <summary>
    /// Ohne Kandidat (Papierkorb, Behalten-Markierungen, Unmonitor einer Pflicht ohne Kandidat, Löschen eines Users):
    /// alle Bezüge ausdrücklich, <paramref name="now"/> wird auf µs gekürzt.
    /// </summary>
    public static CleanupAuditEntry Add(SnugshelfDbContext db, CleanupAuditAction action, Guid? itemId, Guid? candidateId, Guid? runId, Guid? actorId,
        DateTimeOffset now, JsonObject? detail = null, long bytes = 0)
    {
        ArgumentNullException.ThrowIfNull(db);
        var entry = new CleanupAuditEntry
        {
            CandidateId = candidateId, RunId = runId, ItemId = itemId, Action = action, Bytes = bytes, ActorId = actorId,
            At = SnugshelfDbContext.TruncateToMicroseconds(now), Detail = (detail ?? []).ToJsonString(),
        };
        db.CleanupAuditEntries.Add(entry);
        return entry;
    }
}
