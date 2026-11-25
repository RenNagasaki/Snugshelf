using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Selbst gelöschte oder verschobene Dateien (D106 (6), Review B-2, H-1). <see cref="RecordAsync"/> schreibt sie in der
/// Transaktion des Schritts an den Kandidaten, beim ersten Eintrag einer *arr-Löschung samt <c>ArrUnmonitorPending</c>
/// (D106 (3)). <see cref="ListAsync"/> liest sie für den Scanner, damit auch ein schon laufender Scan und der Teil-Scan
/// eines *arr-Webhooks sie als entfernt nehmen (ohne Frist, nicht im Massenverlust-Schutz).
/// </summary>
public interface ICleanupFileRemovals
{
    /// <summary>
    /// Vereinigt <paramref name="files"/> mit <c>FilesDeleted</c> des Kandidaten (je <c>MediaFileId</c> einmal).
    /// <paramref name="unmonitor"/>: die Unmonitor-Pflicht einer <c>DeleteViaArr</c>-Löschung, angelegt nur, wenn der
    /// Kandidat noch keine hat.
    /// </summary>
    Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, ArrUnmonitorPending? unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>MediaFile</c>-IDs aus <c>FilesDeleted</c> der Kandidaten der Bibliothek, die seit <paramref name="since"/> geändert wurden.</summary>
    Task<IReadOnlySet<Guid>> ListAsync(SnugshelfDbContext db, Guid libraryId, DateTimeOffset since, CancellationToken cancellationToken);
}

public sealed class CleanupFileRemovals : ICleanupFileRemovals
{
    public async Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, ArrUnmonitorPending? unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(files);
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        var known = CleanupFiles.Read(candidate.FilesDeleted).ToList();
        foreach (var file in files.Where(f => known.All(k => k.MediaFileId != f.MediaFileId)))
            known.Add(file);
        candidate.FilesDeleted = CleanupFiles.Write(known);
        candidate.ChangedAt = now;
        if (unmonitor is not null && known.Count > 0
            && !await db.ArrUnmonitorPending.AnyAsync(a => a.CandidateId == candidateId, cancellationToken).ConfigureAwait(false))
        {
            unmonitor.CandidateId = candidateId;
            unmonitor.LibraryId ??= candidate.LibraryId;
            unmonitor.CreatedAt = now;
            db.ArrUnmonitorPending.Add(unmonitor);
        }
    }

    public async Task<IReadOnlySet<Guid>> ListAsync(SnugshelfDbContext db, Guid libraryId, DateTimeOffset since, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = await db.CleanupCandidates.AsNoTracking()
            .Where(c => c.LibraryId == libraryId && c.ChangedAt >= since && c.FilesDeleted != "[]"
                && (c.State == CleanupCandidateState.Executing || c.State == CleanupCandidateState.Deleted || c.State == CleanupCandidateState.Failed))
            .Select(c => c.FilesDeleted)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.SelectMany(CleanupFiles.Read).Select(f => f.MediaFileId).ToHashSet();
    }
}
