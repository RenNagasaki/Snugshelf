using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Problems;
using Snugshelf.Data.Items;
using Snugshelf.Data.Notices;

namespace Snugshelf.Data.Cleanup;

/// <summary>Fehler- und Hinweis-Codes der Teilnehmer <c>cleanup</c> (Texte: <c>item.protected</c> in <c>metadata.json</c>, sonst <c>cleanup.json</c>).</summary>
public static class CleanupDataErrors
{
    /// <summary>Admin-Schutz an einem der Items (409, nur <c>item-purge</c>).</summary>
    public const string ItemProtected = "item.protected";

    /// <summary>Hinweis: <c>.snugshelf-trash</c> blieb auf der Platte, die Zeilen sind weg.</summary>
    public const string TrashLeft = "cleanup.trash_left";
}

/// <summary>
/// Fachregel für Kandidaten, die eine harte Löschung mitnimmt (Review Restplan M-13). Läuft im Kontext und in der
/// Transaktion des Purgers, bevor <see cref="CleanupPurgeParticipant"/> die Zeilen löscht, ohne Netzaufrufe: Offene
/// Unmonitors bleiben ohnehin in <c>ExternalPendingAction</c> (D106 (3)). Standard ohne Wirkung, die Pläne von Welle 1
/// registrieren ihre Umsetzung (die zuletzt registrierte gewinnt).
/// </summary>
public interface ICleanupPurgePolicy
{
    Task BeforePurgeAsync(SnugshelfDbContext db, PurgeBatch batch, IReadOnlyList<CleanupCandidate> candidates, CancellationToken cancellationToken);
}

/// <summary>Standard von <see cref="ICleanupPurgePolicy"/>.</summary>
public sealed class NoCleanupPurgePolicy : ICleanupPurgePolicy
{
    public Task BeforePurgeAsync(SnugshelfDbContext db, PurgeBatch batch, IReadOnlyList<CleanupCandidate> candidates, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>
/// Harte Löschung (D53, D106 (3), Review M-11): lehnt nur bei <see cref="PurgeReason.ItemPurge"/> und Admin-Schutz an einem
/// Batch-Item ab (<c>item.protected</c>), Kandidaten nie. Löscht Kandidaten (auch <c>Executing</c>) und
/// Behalten-Markierungen der Batch-Items, setzt die Verweise darauf vorher auf <c>null</c>. Bei der Bibliothekslöschung
/// (letzter Batch) und der Ordner-Entfernung löscht er die <c>TrashEntry</c>-Zeilen der Ordner mit Hinweis, bei der
/// Bibliothekslöschung gehen Regeln ohne verbleibende Bibliothek in den DryRun.
/// </summary>
public sealed class CleanupPurgeParticipant(IEnumerable<ICleanupPurgePolicy> policies, TimeProvider time) : IItemPurgeParticipant
{
    private readonly ICleanupPurgePolicy _policy = policies.LastOrDefault() ?? new NoCleanupPurgePolicy();

    public string Module => "cleanup";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public async Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Reason != PurgeReason.ItemPurge || batch.ItemIds.Count == 0)
            return null;
        var ids = batch.ItemIds.ToList();
        var locked = await db.KeepMarks.AnyAsync(k => k.Locked && ids.Contains(k.ItemId), cancellationToken).ConfigureAwait(false);
        return locked
            ? new PurgeRefusal(CleanupDataErrors.ItemProtected, "An admin protects this item or one of its children.", ProblemText.Of("problems.item.protected.admin_lock"))
            : null;
    }

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        var now = time.GetUtcNow();
        if (batch.ItemIds.Count > 0)
        {
            var ids = batch.ItemIds.ToList();
            var candidates = await db.CleanupCandidates.Where(c => ids.Contains(c.ItemId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (candidates.Count > 0)
            {
                await _policy.BeforePurgeAsync(db, batch, candidates, cancellationToken).ConfigureAwait(false);
                counters["cleanup.candidates"] = await CleanupRows.DeleteCandidatesAsync(db, [.. candidates.Select(c => c.Id)], cancellationToken)
                    .ConfigureAwait(false);
            }
            var marks = await db.KeepMarks.Where(k => ids.Contains(k.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (marks > 0)
                counters["cleanup.keepMarks"] = marks;
        }

        IReadOnlyList<Guid> folders = batch switch
        {
            { Reason: PurgeReason.FolderRemove, LibraryFolderId: { } folder } => [folder],
            { Reason: PurgeReason.LibraryDelete, IsFinal: true } => await db.LibraryFolders.Where(f => f.LibraryId == batch.LibraryId)
                .Select(f => f.Id).ToListAsync(cancellationToken).ConfigureAwait(false),
            _ => [],
        };
        if (folders.Count > 0)
        {
            var trash = await DeleteTrashEntriesAsync(db, folders, now, cancellationToken).ConfigureAwait(false);
            if (trash > 0)
                counters["cleanup.trashEntries"] = trash;
        }

        if (batch is { Reason: PurgeReason.LibraryDelete, IsFinal: true })
        {
            var orphaned = await db.CleanupRuleLibraries
                .Where(l => l.LibraryId == batch.LibraryId)
                .Select(l => l.RuleId)
                .Where(r => !db.CleanupRuleLibraries.Any(o => o.RuleId == r && o.LibraryId != batch.LibraryId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var reset = await CleanupRuleTransitions.ToDryRunAsync(db, orphaned, CleanupDryRunReasons.NoLibrary, now, cancellationToken).ConfigureAwait(false);
            if (reset > 0)
                counters["cleanup.rulesToDryRun"] = reset;
        }
        return counters;
    }

    /// <summary>Löscht die Zeilen der Ordner, die Dateien bleiben liegen (nie außerhalb der Bibliotheksordner löschen), mit Hinweis.</summary>
    private static async Task<int> DeleteTrashEntriesAsync(SnugshelfDbContext db, IReadOnlyList<Guid> folderIds, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var ids = folderIds.ToList();
        var left = await (from entry in db.TrashEntries
                          join folder in db.LibraryFolders on entry.LibraryFolderId equals folder.Id
                          where ids.Contains(entry.LibraryFolderId) && entry.PurgedAt == null && entry.RestoredAt == null
                          group entry by folder.Path into g
                          select new { Path = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var folder in left)
        {
            await AdminNoticeService.UpsertAsync(db, AdminNoticeSeverity.Warning, CleanupDataErrors.TrashLeft, "folder:" + folder.Path,
                $"{folder.Count} files remain in '{folder.Path}/.snugshelf-trash'. Snugshelf no longer manages them; delete them by hand if you do not need them.",
                now, cancellationToken).ConfigureAwait(false);
        }
        return await db.TrashEntries.Where(t => ids.Contains(t.LibraryFolderId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Zusammenführen nach D67 (D106 (5), Review H-8): lehnt nie ab. Unter dem Lauf-Lock führt niemand einen Kandidaten aus,
/// ein <c>Executing</c>-Kandidat ist also unterbrochen und wandert mit. Aktive Kandidaten der Quelle gehen ans Ziel, trifft
/// einer auf einen aktiven am Ziel, gewinnt der mit dem späteren <c>DeleteAt</c>, der andere wird <c>Released</c>
/// (<c>superseded</c>). Behalten-Markierungen: je User gewinnt das Ziel, ein <c>Locked</c> am Ziel gewinnt.
/// Alles per <c>ExecuteUpdate</c>/<c>ExecuteDelete</c> in fester Reihenfolge, damit kein Zwischenstand einen
/// partiellen Unique-Index verletzt.
/// </summary>
public sealed class CleanupMergeParticipant(TimeProvider time) : IItemMergeParticipant
{
    public string Module => "cleanup";

    public async Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var ids = merge.Pairs.SelectMany(p => new[] { p.FromItemId, p.IntoItemId }).ToList();
        var active = await db.CleanupCandidates
            .AnyAsync(c => ids.Contains(c.ItemId) && (c.State == CleanupCandidateState.Pending || c.State == CleanupCandidateState.Executing), cancellationToken)
            .ConfigureAwait(false);
        return active ? [JobLockKeys.CleanupRun] : [];
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long candidates = 0, superseded = 0, marks = 0;
        foreach (var pair in merge.Pairs)
        {
            // Aktive Kandidaten auf Item-Ebene: höchstens einer je Item, der spätere gewinnt.
            var fromActive = await ActiveItemCandidate(db, pair.FromItemId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            var intoActive = await ActiveItemCandidate(db, pair.IntoItemId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (fromActive is not null && intoActive is not null)
            {
                var loser = fromActive.DeleteAt >= intoActive.DeleteAt ? intoActive.Id : fromActive.Id;
                superseded += await db.CleanupCandidates.Where(c => c.Id == loser).ExecuteUpdateAsync(u => u
                    .SetProperty(c => c.State, CleanupCandidateState.Released)
                    .SetProperty(c => c.ReleasedReason, CleanupReleaseReasons.Superseded)
                    .SetProperty(c => c.ChangedAt, SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()))
                    .SetProperty(c => c.Version, c => c.Version + 1), cancellationToken).ConfigureAwait(false);
            }
            // ChangedAt drives the delta sync of the target item's card (DeleteAt), so it moves with the item.
            candidates += await db.CleanupCandidates.Where(c => c.ItemId == pair.FromItemId).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.ItemId, pair.IntoItemId)
                .SetProperty(c => c.ChangedAt, SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()))
                .SetProperty(c => c.Version, c => c.Version + 1), cancellationToken).ConfigureAwait(false);

            // Behalten-Markierungen: erst die Verlierer löschen, dann den Rest umhängen.
            var intoUsers = db.KeepMarks.Where(k => k.ItemId == pair.IntoItemId && !k.Locked).Select(k => k.UserId);
            marks += await db.KeepMarks.Where(k => k.ItemId == pair.FromItemId && !k.Locked && intoUsers.Contains(k.UserId))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            if (await db.KeepMarks.AnyAsync(k => k.ItemId == pair.IntoItemId && k.Locked, cancellationToken).ConfigureAwait(false))
            {
                marks += await db.KeepMarks.Where(k => k.ItemId == pair.FromItemId && k.Locked).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            await db.KeepMarks.Where(k => k.ItemId == pair.FromItemId).ExecuteUpdateAsync(u => u
                .SetProperty(k => k.ItemId, pair.IntoItemId)
                .SetProperty(k => k.Version, k => k.Version + 1), cancellationToken).ConfigureAwait(false);

            await db.TrashEntries.Where(t => t.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.ItemId, (Guid?)pair.IntoItemId), cancellationToken).ConfigureAwait(false);
        }
        if (candidates > 0)
            counters["cleanup.candidates"] = candidates;
        if (superseded > 0)
            counters["cleanup.superseded"] = superseded;
        if (marks > 0)
            counters["cleanup.keepMarksDropped"] = marks;
        return counters;
    }

    private static IQueryable<CleanupCandidate> ActiveItemCandidate(SnugshelfDbContext db, Guid itemId) =>
        db.CleanupCandidates.Where(c => c.ItemId == itemId && c.MediaVersionId == null
            && (c.State == CleanupCandidateState.Pending || c.State == CleanupCandidateState.Executing));
}

/// <summary>Gemeinsames Löschen von Zeilen der Lösch-Regeln (Teilnehmer, Aufbewahrung).</summary>
public static class CleanupRows
{
    /// <summary>
    /// Löscht Kandidaten. Verweise aus Audit, Papierkorb und <c>ExternalPendingAction</c> setzt der Kontext vorher selbst auf
    /// <c>null</c>, weil <c>ExecuteDelete</c> am Change Tracker vorbeigeht (das <c>ON DELETE SET NULL</c> der DB bleibt die
    /// Absicherung). <c>CleanupCandidateRule</c> fällt per <c>CASCADE</c>.
    /// </summary>
    public static async Task<int> DeleteCandidatesAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> candidateIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(candidateIds);
        if (candidateIds.Count == 0)
            return 0;
        var ids = candidateIds.Select(id => (Guid?)id).ToList();
        await db.CleanupAuditEntries.Where(a => ids.Contains(a.CandidateId))
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.CandidateId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        await db.TrashEntries.Where(t => ids.Contains(t.CandidateId))
            .ExecuteUpdateAsync(u => u.SetProperty(t => t.CandidateId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        await db.ExternalPendingActions.Where(a => ids.Contains(a.CandidateId))
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.CandidateId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        var plain = candidateIds.ToList();
        await db.CleanupCandidateRules.Where(r => plain.Contains(r.CandidateId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return await db.CleanupCandidates.Where(c => plain.Contains(c.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}
