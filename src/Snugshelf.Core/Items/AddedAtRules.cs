using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Items;

/// <summary>
/// <c>AddedAt</c> nach Rangfolge statt Minimum (D19, ARCHITECTURE §5): belastbare Quellen (*arr-<c>dateAdded</c>, NFO
/// <c>&lt;dateadded&gt;</c>, ein Import) vor der MTime, die nur beim Erst-Scan eines Ordners zählt, sonst der Fundzeitpunkt.
/// Entpacker (SABnzbd, NZBGet über unrar/7z), <c>rsync -a</c> und <c>cp -p</c> erhalten alte MTimes, deshalb nie das Minimum.
/// Liegt in Core, weil Scan und Import (D92) dieselbe Rangfolge brauchen (Review Restplan H-6).
/// </summary>
public static class AddedAtRules
{
    /// <summary>Werte davor gelten als unplausibel (ARCHITECTURE §5).</summary>
    public static readonly DateTimeOffset Earliest = new(1990, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Kleine Uhrabweichung zwischen NAS und Server ist kein Wert „in der Zukunft“.</summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromMinutes(5);

    public static bool IsPlausible(DateTimeOffset value, DateTimeOffset now) => value >= Earliest && value <= now + FutureTolerance;

    /// <summary>Für ein neu gefundenes Item.</summary>
    /// <param name="now">Fundzeitpunkt.</param>
    /// <param name="arrDateAdded"><c>dateAdded</c> der Datei in der *arr-Instanz der Bibliothek.</param>
    /// <param name="nfoDateAdded"><c>&lt;dateadded&gt;</c> der NFO.</param>
    /// <param name="mtime">MTime der Datei.</param>
    /// <param name="initialScan">Der Ordner hat noch kein <c>InitialScanCompletedAt</c>.</param>
    public static (DateTimeOffset At, AddedAtSource Source) Resolve(
        DateTimeOffset now, DateTimeOffset? arrDateAdded, DateTimeOffset? nfoDateAdded, DateTimeOffset mtime, bool initialScan)
    {
        if (Reliable(now, arrDateAdded, nfoDateAdded) is { } reliable)
            return reliable;
        if (initialScan && IsPlausible(mtime, now))
            return (mtime, AddedAtSource.MTime);
        return (now, AddedAtSource.Scan);
    }

    /// <summary>
    /// Für ein vorhandenes Item: Eine belastbare Quelle, die später dazukommt (*arr verknüpft, NFO geschrieben),
    /// ersetzt einen Wert mit Quelle <c>MTime</c> oder <c>Scan</c> in beide Richtungen. Belastbare Werte bleiben.
    /// </summary>
    public static (DateTimeOffset At, AddedAtSource Source)? Reapply(
        AddedAtSource current, DateTimeOffset now, DateTimeOffset? arrDateAdded, DateTimeOffset? nfoDateAdded)
    {
        if (current is not (AddedAtSource.MTime or AddedAtSource.Scan))
            return null;
        return Reliable(now, arrDateAdded, nfoDateAdded);
    }

    /// <summary>
    /// <c>AddedAt</c> aus einem Import (D19, D92). Belastbar (Fundzeitpunkt der Quelle) wirkt wie <see cref="AddedAtSource.Import"/>:
    /// ersetzt <c>MTime</c>/<c>Scan</c> in beide Richtungen, <c>Arr</c>/<c>Nfo</c>/<c>Import</c> nur, wenn früher. Nicht
    /// belastbar (Dateizeit, die die Quelle übernommen hat) wirkt wie die eigene MTime: ersetzt nur einen <c>Scan</c>-Wert
    /// und nur, wenn früher. Unplausible Werte (vor 1990, in der Zukunft) ändern nie etwas. <c>null</c> = unverändert.
    /// </summary>
    public static (DateTimeOffset At, AddedAtSource Source)? ApplyImport(
        DateTimeOffset current, AddedAtSource currentSource, DateTimeOffset imported, bool reliable, DateTimeOffset now)
    {
        if (!IsPlausible(imported, now))
            return null;
        if (!reliable)
            return currentSource == AddedAtSource.Scan && imported < current ? (imported, AddedAtSource.MTime) : null;
        if (currentSource is AddedAtSource.MTime or AddedAtSource.Scan)
            return (imported, AddedAtSource.Import);
        return imported < current ? (imported, AddedAtSource.Import) : null;
    }

    /// <summary>Das Minimum der plausiblen belastbaren Quellen, bei Gleichstand *arr.</summary>
    private static (DateTimeOffset, AddedAtSource)? Reliable(DateTimeOffset now, DateTimeOffset? arr, DateTimeOffset? nfo)
    {
        var arrOk = arr is { } a && IsPlausible(a, now);
        var nfoOk = nfo is { } n && IsPlausible(n, now);
        if (arrOk && (!nfoOk || arr!.Value <= nfo!.Value))
            return (arr!.Value, AddedAtSource.Arr);
        if (nfoOk)
            return (nfo!.Value, AddedAtSource.Nfo);
        return null;
    }
}
