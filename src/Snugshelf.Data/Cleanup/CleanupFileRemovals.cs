using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Selbst gelöschte oder verschobene Dateien (D106 (6), Review B-2, H-1). <see cref="RecordAsync"/> schreibt sie in der
/// Transaktion des Schritts an den Kandidaten, beim ersten Eintrag einer *arr-Löschung je Instanz samt <c>ExternalPendingAction</c>
/// (D106 (3), one duty per candidate and instance since D145). <see cref="ListAsync"/> liest sie für den Scanner, damit auch ein schon laufender Scan und der Teil-Scan
/// eines *arr-Webhooks sie als entfernt nehmen (ohne Frist, nicht im Massenverlust-Schutz).
/// </summary>
public interface ICleanupFileRemovals
{
    /// <summary>
    /// Vereinigt <paramref name="files"/> mit <c>FilesDeleted</c> des Kandidaten (je <c>MediaFileId</c> einmal). Throws
    /// <see cref="InvalidOperationException"/> for a row with an element from before <c>ManagerEntryKeys</c>
    /// (<see cref="CleanupDeletedFile.LegacyKeys"/>).
    /// <paramref name="unmonitor"/>: the unmonitor duties of a <c>DeleteViaArr</c> deletion, each added only when the
    /// candidate has none for its instance yet.
    /// </summary>
    Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, IReadOnlyCollection<ExternalPendingAction> unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary><c>MediaFile</c>-IDs aus <c>FilesDeleted</c> der Kandidaten der Bibliothek, die seit <paramref name="since"/> geändert wurden.</summary>
    Task<IReadOnlySet<Guid>> ListAsync(SnugshelfDbContext db, Guid libraryId, DateTimeOffset since, CancellationToken cancellationToken);
}

public sealed class CleanupFileRemovals : ICleanupFileRemovals
{
    public async Task RecordAsync(SnugshelfDbContext db, Guid candidateId, IReadOnlyCollection<CleanupDeletedFile> files, IReadOnlyCollection<ExternalPendingAction> unmonitor,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(unmonitor);
        var candidate = await db.CleanupCandidates.SingleAsync(c => c.Id == candidateId, cancellationToken).ConfigureAwait(false);
        var known = CleanupFiles.Read(candidate.FilesDeleted).ToList();
        // Rewriting would drop the old key names and with them the only record of the files' owners.
        if (known.Any(f => f.LegacyKeys) || files.Any(f => f.LegacyKeys))
            throw new InvalidOperationException($"Candidate {candidateId} has deleted files with the *arr keys of an older version; they are not rewritten.");
        foreach (var file in files.Where(f => known.All(k => k.MediaFileId != f.MediaFileId)))
            known.Add(file);
        candidate.FilesDeleted = CleanupFiles.Write(known);
        candidate.ChangedAt = now;
        if (known.Count == 0)
            return;
        foreach (var duty in unmonitor.DistinctBy(d => d.ServiceId))
        {
            var instance = duty.ServiceId;
            if (db.ExternalPendingActions.Local.Any(a => a.CandidateId == candidateId && a.ServiceId == instance)
                || await db.ExternalPendingActions.AnyAsync(a => a.CandidateId == candidateId && a.ServiceId == instance, cancellationToken).ConfigureAwait(false))
                continue;
            duty.CandidateId = candidateId;
            duty.LibraryId ??= candidate.LibraryId;
            duty.CreatedAt = now;
            db.ExternalPendingActions.Add(duty);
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
