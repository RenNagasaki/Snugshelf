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
/// <param name="FileNumbering">
/// Ordnung der Datei-Nummern der Bibliothek (<c>EpisodeOrderingRules.FileNumberingOf(Library.Settings)</c>, D48), z. B.
/// <c>tvdb.aired</c>. Serien-Schlüssel mit Nummerierung <c>file</c> oder diesem Paar sind vergleichbar (D93).
/// </param>
/// <param name="PathMappings">Pfad-Mapping der Quelle, Quell-Seite schon über <see cref="SourcePaths.NormalizeMappings"/>.</param>
public sealed record MatchScope(
    Guid LibraryId,
    string FileNumbering,
    IReadOnlyList<PathMapping> PathMappings,
    SourcePlatform Platform);

/// <summary>
/// Der Matching-Kern (Vertrag M3.5 Welle 0, D93, Umsetzung <c>m35-merge</c>): Quell-Abbild → Item. Eine Funktion für Lauf,
/// Neuabgleich und <c>IHistorySync</c>, damit es die Logik nur einmal gibt. Reihenfolge, der erste Treffer gewinnt:
/// <list type="number">
/// <item>Eigene externe ID (passende Art, kein Kreuz-Treffer Film/Serie). Bei Episoden nur, wenn
/// <see cref="SourceEpisode.Ordering"/> gleich <c>EpisodeOrderingRules.IdsFollow(wirksame Ordnung, FileNumbering)</c> ist, und
/// dann nur die ID des Anbieters dieses Paars (<c>EpisodeOrderingRules.ProviderOf</c>), sonst wird die eigene ID übersprungen
/// (sie zeigte auf eine andere Folge als die Datei). Die wirksame Ordnung stammt von der Serie des Kandidaten (Episode →
/// Staffel → Serie, Cache je Serie).</item>
/// <item>Bei Episoden Serien-ID + Staffel + Episode, wenn <see cref="SourceEpisode.Numbering"/> nach
/// <c>EpisodeOrderingRules.NumbersComparable</c> zur Bibliothek passt. Verglichen wird mit den Nummern der Episoden-Items
/// (<c>ParentIndexNumber</c>/<c>IndexNumber</c>, immer Dateinummern).</item>
/// <item>Pfad: rückwärts. Die lokalen Pfade der Bibliothek laufen über <c>IPathMapper.ToForeign</c> und den
/// Vergleichsschlüssel aus <see cref="SourcePaths"/>, einmal je <see cref="MatchScope"/> (Cache im Matcher, nicht je
/// Abbild), Vergleich mit <see cref="SourceSnapshot.SourcePath"/> (Review M3.5 M-1).</item>
/// </list>
/// Eine Stufe ohne Treffer oder eine übersprungene Stufe führt zur nächsten. Mehrere Treffer in einer Stufe →
/// <c>Conflict</c> mit den Kandidaten. Ohne Mehrfach-Treffer gibt es <c>Conflict</c> nur für eine Episode, deren eigene
/// IDs übersprungen wurden und die auch über Nummern und Pfad nichts trifft, sonst <c>Unmatched</c>. Nur aktive Items der
/// Bibliothek (ohne <c>RemovedAt</c>, Bibliothek nicht im Löschen). Liest nur, ändert nichts. Titel + Jahr höchstens als
/// Vorschlag im Bericht, nie hier.
/// </summary>
public interface IImportMatcher
{
    Task<MatchOutcome> MatchAsync(SnugshelfDbContext db, SourceSnapshot snapshot, MatchScope scope, CancellationToken cancellationToken);
}
