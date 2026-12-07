using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Selbst gelöschte oder verschobene Dateien (D106 (6), Review B-2, H-1). <see cref="RecordAsync"/> schreibt sie in der
/// Transaktion des Schritts an den Kandidaten, beim ersten Eintrag einer *arr-Löschung je Instanz samt <c>ArrUnmonitorPending</c>
/// (D106 (3), one duty per candidate and instance since D145). <see cref="ListAsync"/> liest sie für den Scanner, damit auch ein schon laufender Scan und der Teil-Scan
/// eines *arr-Webhooks sie als entfernt nehmen (ohne Frist, nicht im Massenverlust-Schutz).
/// </summary>
public interface ICleanupFileRemovals
{
    /// <summary>
    /// Vereinigt <paramref name="files"/> mit <c>FilesDeleted</c> des Kandidaten (je <c>MediaFileId</c> einmal).
    /// <paramref name="unmonitor"/>: the unmonitor duties of a <c>DeleteViaArr</c> deletion, each added only when the
    /// candidate has none for its instance yet.
    /// </summary>
    Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, IReadOnlyCollection<ArrUnmonitorPending> unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>MediaFile</c>-IDs aus <c>FilesDeleted</c> der Kandidaten der Bibliothek, die seit <paramref name="since"/> geändert wurden.</summary>
    Task<IReadOnlySet<Guid>> ListAsync(SnugshelfDbContext db, Guid libraryId, DateTimeOffset since, CancellationToken cancellationToken);
}

public sealed class CleanupFileRemovals : ICleanupFileRemovals
{
    public async Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, IReadOnlyCollection<ArrUnmonitorPending> unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(unmonitor);
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        var known = CleanupFiles.Read(candidate.FilesDeleted).ToList();
        foreach (var file in files.Where(f => known.All(k => k.MediaFileId != f.MediaFileId)))
            known.Add(file);
        candidate.FilesDeleted = CleanupFiles.Write(known);
        candidate.ChangedAt = now;
        if (known.Count == 0)
            return;
        foreach (var duty in unmonitor.DistinctBy(d => d.ArrInstanceId))
        {
            var instance = duty.ArrInstanceId;
            if (db.ArrUnmonitorPending.Local.Any(a => a.CandidateId == candidateId && a.ArrInstanceId == instance)
                || await db.ArrUnmonitorPending.AnyAsync(a => a.CandidateId == candidateId && a.ArrInstanceId == instance, cancellationToken).ConfigureAwait(false))
                continue;
            duty.CandidateId = candidateId;
            duty.LibraryId ??= candidate.LibraryId;
            duty.CreatedAt = now;
            db.ArrUnmonitorPending.Add(duty);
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
