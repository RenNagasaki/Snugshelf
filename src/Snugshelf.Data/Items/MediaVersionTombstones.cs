using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Items;

/// <summary>Ergebnis von <see cref="MediaVersionTombstones.ApplyAsync"/>: Zahl der neuen Grabsteine und die betroffenen Items.</summary>
public sealed record MediaVersionTombstoneResult(int Versions, IReadOnlyList<Guid> ItemIds)
{
    public static MediaVersionTombstoneResult None { get; } = new(0, []);
}

/// <summary>
/// Grabsteine für Versionen (DATA_MODEL „MediaVersion“, Review <c>2026-11-21-m2-plans</c> H-6, D75): Eine Version, deren
/// Dateien alle seit spätestens <c>cutoff</c> fehlen, während das Item eine andere Version mit vorhandener Datei hat, bekommt
/// <c>RemovedAt</c>, dieselbe Transaktion löscht ihre Dateien (Spuren per FK <c>CASCADE</c>). Die letzte Version wird nie
/// Grabstein, dort bleibt es beim <c>RemovedAt</c> am Item. Eine Stelle für Scanner und Refresher (Plan <c>m2-versions</c>).
/// Arbeitet per <c>ExecuteUpdate</c>/<c>ExecuteDelete</c>: Getrackte Dateien dieser Versionen darf der Aufrufer danach nicht
/// mehr speichern (der Scanner ruft es nach seinem letzten Commit).
/// </summary>
public static class MediaVersionTombstones
{
    /// <summary>IDs je Abfrage (SQLite-Grenze für Parameter, wie <c>ItemVisibilityCache</c>).</summary>
    private const int Chunk = 500;

    /// <summary>
    /// Setzt Grabsteine für die Versionen von <paramref name="itemIds"/> (Blätter: Film, Episode). Läuft in der offenen
    /// Transaktion des Aufrufers, sonst in einer eigenen. Zweiter Fall (M4 Welle 0c, R-M5): Dateien aus
    /// <paramref name="removedFileIds"/> (von den Lösch-Regeln selbst gelöscht, D106 (6)) gelten ohne Frist als entfernt,
    /// sobald sie fehlen.
    /// </summary>
    public static async Task<MediaVersionTombstoneResult> ApplyAsync(
        SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, DateTimeOffset cutoff, DateTimeOffset now, CancellationToken cancellationToken,
        IReadOnlyCollection<Guid>? removedFileIds = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        var removed = (removedFileIds ?? []).Distinct().ToList();
        var found = new List<(Guid Id, Guid ItemId)>();
        foreach (var chunk in itemIds.Distinct().Chunk(Chunk))
        {
            var rows = await db.MediaVersions.AsNoTracking()
                .Where(v => chunk.Contains(v.ItemId) && v.RemovedAt == null
                    && v.Files.Any()
                    && v.Files.All(f => f.MissingSince != null && (f.MissingSince <= cutoff || removed.Contains(f.Id)))
                    && db.MediaVersions.Any(o => o.ItemId == v.ItemId && o.Id != v.Id && o.RemovedAt == null && o.Files.Any(f => f.MissingSince == null)))
                .Select(v => new { v.Id, v.ItemId }).ToListAsync(cancellationToken).ConfigureAwait(false);
            found.AddRange(rows.Select(r => (r.Id, r.ItemId)));
        }
        if (found.Count == 0)
            return MediaVersionTombstoneResult.None;

        var removedAt = SnugshelfDbContext.TruncateToMicroseconds(now);
        var own = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false)
            : null;
        try
        {
            foreach (var chunk in found.Select(f => f.Id).Chunk(Chunk))
            {
                // Erst die Marke, dann die Dateien: Bricht es dazwischen ab, räumt housekeeping den Grabstein samt Dateien ab.
                await db.MediaVersions.Where(v => chunk.Contains(v.Id))
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.RemovedAt, removedAt), cancellationToken).ConfigureAwait(false);
                await db.MediaFiles.Where(f => chunk.Contains(f.MediaVersionId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            if (own is not null)
                await own.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (own is not null)
                await own.DisposeAsync().ConfigureAwait(false);
        }
        return new MediaVersionTombstoneResult(found.Count, [.. found.Select(f => f.ItemId).Distinct()]);
    }
}
