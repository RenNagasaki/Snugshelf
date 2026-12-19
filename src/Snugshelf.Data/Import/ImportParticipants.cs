using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.History;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Import;

/// <summary>Gemeinsame Abfragen der Import-Teilnehmer (M3.5 Welle 0).</summary>
internal static class ImportRows
{
    /// <summary>
    /// <c>import-source:{id}</c> jeder Quelle mit Quell-Items an Items der Bibliothek oder einer Bibliotheks-Zuordnung auf
    /// sie (Obermenge für eine harte Löschung in der Bibliothek).
    /// </summary>
    public static async Task<IReadOnlyList<string>> SourceLocksForLibraryAsync(SnugshelfDbContext db, Guid libraryId, CancellationToken cancellationToken)
    {
        var mapped = db.ImportSourceLibraries.Where(l => l.LibraryId == libraryId).Select(l => l.ImportSourceId);
        var matched = from s in db.ImportSourceItems
                      join i in db.Items on s.ItemId equals (Guid?)i.Id
                      where i.LibraryId == libraryId
                      select s.ImportSourceId;
        var ids = await mapped.Union(matched).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. ids.Select(JobLockKeys.ImportSource)];
    }

    /// <summary>Leert die <c>Hash</c>-Werte der Records (D47) und setzt Offsets auf 0, wenn <paramref name="zeroOffsets"/>.</summary>
    public static Task<int> ResetRecordsAsync(SnugshelfDbContext db, IQueryable<Guid> sourceItemIds, bool zeroOffsets, CancellationToken cancellationToken) =>
        zeroOffsets
            ? db.ImportRecords.Where(r => sourceItemIds.Contains(r.ImportSourceItemId))
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Hash, (string?)null).SetProperty(r => r.ImportedPlayOffset, 0), cancellationToken)
            : db.ImportRecords.Where(r => sourceItemIds.Contains(r.ImportSourceItemId))
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.Hash, (string?)null), cancellationToken);
}

/// <summary>
/// Harte Löschung (D47, D53). <see cref="PurgeReason.ItemPurge"/>: Import-Events der Items parken (<c>ItemId = null</c>),
/// ihre Quell-Items gehen auf <c>Unmatched</c>/<c>Auto</c>, Offsets 0, <c>Hash</c> geleert, auch eine manuelle Zuordnung
/// (D49). <see cref="PurgeReason.LibraryDelete"/>: Quell-Items an den Items samt Records, Schlüsseln und Import-Events ganz
/// weg, im letzten Batch dazu die ungematchten Quell-Items der Quell-Bibliotheken, die auf die Bibliothek abgebildet sind,
/// samt ihren geparkten Events. Lehnt nie ab.
/// </summary>
public sealed class ImportPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "import";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return reason == PurgeReason.FolderRemove
            ? Task.FromResult<IReadOnlyList<string>>([])
            : ImportRows.SourceLocksForLibraryAsync(db, libraryId, cancellationToken);
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        switch (batch.Reason)
        {
            case PurgeReason.ItemPurge:
                await ParkAsync(db, batch.ItemIds, counters, cancellationToken).ConfigureAwait(false);
                break;
            case PurgeReason.LibraryDelete:
                await RemoveAsync(db, batch, counters, cancellationToken).ConfigureAwait(false);
                break;
            case PurgeReason.FolderRemove:
                break;
        }
        return counters;
    }

    private static async Task ParkAsync(SnugshelfDbContext db, IReadOnlyList<Guid> itemIds, PurgeCounters counters, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
            return;
        var ids = itemIds.Select(i => (Guid?)i).ToList();
        var parked = await db.PlayEvents.Where(e => e.Origin == PlayOrigin.Import && ids.Contains(e.ItemId))
            .ExecuteUpdateAsync(u => u.SetProperty(e => e.ItemId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        var sourceItems = db.ImportSourceItems.Where(s => ids.Contains(s.ItemId)).Select(s => s.Id);
        await ImportRows.ResetRecordsAsync(db, sourceItems, zeroOffsets: true, cancellationToken).ConfigureAwait(false);
        var unmatched = await db.ImportSourceItems.Where(s => ids.Contains(s.ItemId))
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.ItemId, (Guid?)null)
                .SetProperty(s => s.Status, ImportMatchStatus.Unmatched)
                .SetProperty(s => s.MatchedBy, ImportMatchedBy.Auto), cancellationToken).ConfigureAwait(false);
        if (parked > 0)
            counters["import.parkedEvents"] = parked;
        if (unmatched > 0)
            counters["import.sourceItems"] = unmatched;
    }

    private static async Task RemoveAsync(SnugshelfDbContext db, PurgeBatch batch, PurgeCounters counters, CancellationToken cancellationToken)
    {
        long events = 0;
        long sourceItems = 0;
        if (batch.ItemIds.Count > 0)
        {
            var ids = batch.ItemIds.Select(i => (Guid?)i).ToList();
            events += await db.PlayEvents.Where(e => e.Origin == PlayOrigin.Import && ids.Contains(e.ItemId))
                .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            // Records und Suchschlüssel per FK CASCADE.
            sourceItems += await db.ImportSourceItems.Where(s => ids.Contains(s.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (batch.IsFinal)
        {
            // Ungematchte Quell-Items der abgebildeten Quell-Bibliotheken hätten sonst keine Bibliothek mehr (die Zuordnung
            // fällt per CASCADE mit der Bibliothek). Ihre geparkten Events gehören zu ihnen.
            var orphans = from s in db.ImportSourceItems
                          join l in db.ImportSourceLibraries on new { s.ImportSourceId, s.SourceLibraryKey } equals new { l.ImportSourceId, l.SourceLibraryKey }
                          where l.LibraryId == batch.LibraryId && s.ItemId == null
                          select s;
            var keys = await orphans.Select(s => new { s.ImportSourceId, s.SourceItemKey }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var group in keys.GroupBy(k => k.ImportSourceId))
            {
                var sourceId = group.Key;
                foreach (var chunk in group.Select(k => k.SourceItemKey).Chunk(500))
                {
                    events += await db.PlayEvents
                        .Where(e => e.ItemId == null && e.ImportSourceId == sourceId && chunk.Contains(e.SourceItemKey!))
                        .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            sourceItems += await orphans.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (events > 0)
            counters["import.events"] = events;
        if (sourceItems > 0)
            counters["import.sourceItems"] = sourceItems;
    }
}

/// <summary>
/// Zusammenführen nach D67: Quell-Items des neuen Items zeigen danach auf das Ziel (auch manuelle Zuordnungen, D49), die
/// <c>Hash</c>-Werte ihrer Records werden geleert (D47). Die Events zieht der Teilnehmer <c>history</c> mit. Danach
/// <c>PlayCount</c> der Ziele samt Offsets neu (der Teilnehmer <c>history</c> lief ggf. vor dem Umhängen). Holt die
/// <c>import-source:{id}</c> der betroffenen Quellen. Lehnt nie ab.
/// </summary>
public sealed class ImportMergeParticipant(IPlayCountRebuilder rebuilder) : IItemMergeParticipant
{
    public string Module => "import";

    public async Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var from = merge.Pairs.Select(p => (Guid?)p.FromItemId).ToList();
        var ids = await db.ImportSourceItems.AsNoTracking().Where(s => from.Contains(s.ItemId)).Select(s => s.ImportSourceId)
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. ids.Select(JobLockKeys.ImportSource)];
    }

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long moved = 0;
        var targets = new HashSet<Guid>();
        foreach (var pair in merge.Pairs)
        {
            var sourceItems = db.ImportSourceItems.Where(s => s.ItemId == pair.FromItemId).Select(s => s.Id);
            if (await ImportRows.ResetRecordsAsync(db, sourceItems, zeroOffsets: false, cancellationToken).ConfigureAwait(false) == 0
                && !await sourceItems.AnyAsync(cancellationToken).ConfigureAwait(false))
                continue;
            moved += await db.ImportSourceItems.Where(s => s.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.ItemId, (Guid?)pair.IntoItemId), cancellationToken).ConfigureAwait(false);
            targets.Add(pair.IntoItemId);
        }
        if (targets.Count > 0)
            await rebuilder.RebuildAsync(db, null, targets, cancellationToken).ConfigureAwait(false);
        if (moved > 0)
            counters["import.sourceItems"] = moved;
        return counters;
    }
}

/// <summary>
/// Löschtabelle (ARCHITECTURE §7, D37): <c>ImportRecord</c> löschen, <c>ImportAccountMap.UserId</c> auf <c>null</c>
/// („überspringen“). Die Import-Events behandelt <c>HistoryUserDeletionStep</c> mit dem Rest von <c>PlayEvent</c>.
/// </summary>
internal sealed class ImportUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["ImportAccountMap", "ImportRecord"];

    public int Order => 35;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        await db.ImportRecords.Where(r => r.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ImportAccountMaps.Where(m => m.UserId == context.UserId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.UserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
    }
}
