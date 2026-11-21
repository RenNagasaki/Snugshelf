namespace Snugshelf.Data.Items;

/// <summary>
/// Grabsteine für Versionen (DATA_MODEL „MediaVersion“, Review <c>2026-11-21-m2-plans</c> H-6): Eine Version, deren
/// Dateien alle seit vor <c>cutoff</c> fehlen, während das Item eine andere Version mit vorhandener Datei hat, bekommt
/// <c>RemovedAt</c>, dieselbe Transaktion löscht ihre Dateien und Spuren. Die letzte Version wird nie Grabstein.
/// Eine Stelle für Scanner und Refresher. Platzhalter der Welle 0a, Umsetzung Plan <c>m2-versions</c>.
/// </summary>
public static class MediaVersionTombstones
{
    /// <summary>Setzt Grabsteine für die Versionen von <paramref name="itemIds"/>. Liefert die Zahl der neuen Grabsteine.</summary>
    public static Task<int> ApplyAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid> itemIds, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        return Task.FromResult(0);
    }
}
