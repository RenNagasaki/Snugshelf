using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Import.Matching;

/// <summary>Ergebnis der Matching-Funktion (IMPORT „Matching“).</summary>
/// <param name="ItemId">Nur bei <see cref="ImportMatchStatus.Matched"/>.</param>
/// <param name="Candidates">Bei <see cref="ImportMatchStatus.Conflict"/> die Kandidaten für den Bericht.</param>
/// <param name="By">Wie getroffen: <c>externalId</c>, <c>showEpisode</c>, <c>path</c>, leer ohne Treffer.</param>
public sealed record MatchOutcome(ImportMatchStatus Status, Guid? ItemId, IReadOnlyList<Guid> Candidates, string? By)
{
    public static MatchOutcome Unmatched { get; } = new(ImportMatchStatus.Unmatched, null, [], null);
}

/// <summary>Wo gesucht wird: die Bibliothek, auf die <see cref="SourceSnapshot.SourceLibraryKey"/> abgebildet ist (<c>ImportSourceLibrary</c>).</summary>
/// <param name="FileNumbering">Ordnung der Datei-Nummern der Bibliothek (<c>Library.Settings.FileNumbering</c>, D48), z. B. <c>tvdb.aired</c>.</param>
/// <param name="PathMappings">Pfad-Mapping der Quelle, Quell-Seite schon über <see cref="SourcePaths.NormalizeMappings"/>.</param>
public sealed record MatchScope(
    Guid LibraryId,
    string FileNumbering,
    IReadOnlyList<PathMapping> PathMappings,
    SourcePlatform Platform);

/// <summary>
/// Der Matching-Kern (Vertrag M3.5 Welle 0, Umsetzung <c>m35-merge</c>): Quell-Abbild → Item. Eine Funktion für Lauf,
/// Neuabgleich und <c>IHistorySync</c>, damit es die Logik nur einmal gibt. Reihenfolge, der erste Treffer gewinnt:
/// eigene externe ID (passende Art, kein Kreuz-Treffer Film/Serie), bei Episoden Serien-ID + Staffel + Episode nur bei
/// gleicher Ordnung (Ordnung der Serie bzw. <see cref="MatchScope.FileNumbering"/>, sonst <c>Conflict</c>), dann der Pfad
/// über das Pfad-Mapping. Mehrere Treffer → <c>Conflict</c>. Nur aktive Items der Bibliothek (ohne <c>RemovedAt</c>,
/// Bibliothek nicht im Löschen). Liest nur, ändert nichts. Titel + Jahr höchstens als Vorschlag im Bericht, nie hier.
/// </summary>
public interface IImportMatcher
{
    Task<MatchOutcome> MatchAsync(SnugshelfDbContext db, SourceSnapshot snapshot, MatchScope scope, CancellationToken cancellationToken);
}
