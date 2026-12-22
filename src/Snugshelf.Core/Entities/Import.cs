using Snugshelf.Core.Import;

namespace Snugshelf.Core.Entities;

// Import der Wiedergabe-Historie (M3.5 Welle 0, DATA_MODEL „Import und Integrationen“, IMPORT.md). Der Kern kennt keine
// quellenspezifischen Begriffe: Schlüssel der Quelle sind undurchsichtiger Text, den der Quell-Handler baut (D90, D91).

/// <summary>
/// Eine Import-Quelle (D11, D44, D46). Wird nie gelöscht, nur archiviert (<see cref="ArchivedAt"/>), weil
/// <c>PlayEvent.ImportSourceId</c> auf sie zeigt (FK <c>RESTRICT</c>). <c>(Type, SourceInstanceKey)</c> ist über alle
/// Quellen eindeutig, archivierte eingeschlossen (D46).
/// </summary>
public sealed class ImportSource : Entity, IVersioned
{
    public const int MaxTypeLength = 200;

    /// <summary><c>IWatchHistorySource.SourceType</c>, z. B. <c>plex</c>.</summary>
    public required string Type { get; set; }

    public required string Name { get; set; }

    /// <summary>Stabiler Schlüssel der Quell-Instanz aus <c>TestAsync</c> (Plex: <c>machineIdentifier</c>, D46).</summary>
    public required string SourceInstanceKey { get; set; }

    /// <summary>URL und Zugangsdaten, mit Data Protection verschlüsselt. Beim Archivieren geleert (D44).</summary>
    public string? ConfigEncrypted { get; set; }

    /// <summary>JSON-Liste von <c>PathMapping (From, To)</c>, nie danach gefiltert. Bleibt beim Archivieren (Neuabgleich).</summary>
    public string PathMappings { get; set; } = "[]";

    /// <summary>Plattform aus dem letzten <c>TestAsync</c>, bestimmt die Pfad-Normalisierung auch ohne erreichbare Quelle (Neuabgleich).</summary>
    public Import.SourcePlatform Platform { get; set; }

    /// <summary>Cron-Ausdruck in <c>Server:TimeZone</c>, <c>null</c> = kein Zeitplan. Beim Archivieren geleert.</summary>
    public string? Schedule { get; set; }

    /// <summary>Der alte Server läuft weiter (D13, D21). Beim Archivieren aus.</summary>
    public bool ParallelMode { get; set; }

    /// <summary>So alt darf der letzte erfolgreiche Lauf vor einem Löschlauf höchstens sein (D21, Standard 6).</summary>
    public int MaxImportAgeHours { get; set; } = 6;

    public DateTimeOffset? LastRunAt { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>
/// Bibliotheks-Zuordnung: eine Quell-Bibliothek → genau eine Snugshelf-Bibliothek, mehrere Quell-Bibliotheken dürfen auf
/// dieselbe zeigen. Schlüssel <c>(ImportSourceId, SourceLibraryKey)</c>. FK <c>LibraryId</c> <c>CASCADE</c>.
/// </summary>
public sealed class ImportSourceLibrary
{
    public Guid ImportSourceId { get; set; }

    public required string SourceLibraryKey { get; set; }

    public Guid LibraryId { get; set; }
}

/// <summary>Account-Zuordnung (dauerhaft, jeder Lauf liest sie). <see cref="UserId"/> <c>null</c> = überspringen (auch nach dem Löschen des Users, D37).</summary>
public sealed class ImportAccountMap
{
    public Guid ImportSourceId { get; set; }

    public required string SourceAccountKey { get; set; }

    public Guid? UserId { get; set; }
}

/// <summary>
/// Quell-Abbild und Match-Ergebnis je Quell-Item, unabhängig vom User (D40, D47, D49, D91). Unique
/// <c>(ImportSourceId, SourceItemKey)</c>. CHECK: <see cref="ImportMatchStatus.Matched"/> ⇔ <see cref="ItemId"/> gesetzt.
/// </summary>
public sealed class ImportSourceItem : Entity
{
    public Guid ImportSourceId { get; set; }

    /// <summary>Identität der Quelle je Quell-Bibliothek (Plex: <c>&lt;librarySectionID&gt;:&lt;guid&gt;</c>, sonst <c>rk:&lt;ratingKey&gt;</c>, D91).</summary>
    public required string SourceItemKey { get; set; }

    public required string SourceLibraryKey { get; set; }

    public ImportItemKind Kind { get; set; }

    /// <summary>FK <c>RESTRICT</c>, nur der Purger und seine Teilnehmer räumen ab (D53).</summary>
    public Guid? ItemId { get; set; }

    public ImportMatchStatus Status { get; set; }

    public ImportMatchedBy MatchedBy { get; set; }

    /// <summary>
    /// Eigene externe IDs, bei Episoden dazu Serien-IDs, Staffel, Episode und Episodenordnung der Quelle (JSON, nie danach
    /// gefiltert, Suche über <see cref="ImportSourceItemKey"/>).
    /// </summary>
    public string SourceExternalIds { get; set; } = "{}";

    /// <summary>Vergleichsschlüssel des Quellpfads (normalisiert, bei Windows/macOS in Großbuchstaben, <c>SourcePaths</c>). Abgleich rückwärts über das aktuelle Pfad-Mapping der Quelle.</summary>
    public string? SourcePath { get; set; }

    /// <summary>Titel und Jahr der Quelle, nur für Bericht, Vorschlag und Export (nicht im <see cref="IdentityHash"/>).</summary>
    public string? Title { get; set; }

    public int? Year { get; set; }

    /// <summary>Hash über das Abbild (Art, IDs, Pfad).</summary>
    public required string IdentityHash { get; set; }

    /// <summary>Ein vollständiger Lauf hat das Quell-Item nicht mehr gefunden, Offsets 0 (D91).</summary>
    public DateTimeOffset? MissingSince { get; set; }
}

public enum ImportMatchStatus
{
    Matched,
    Unmatched,
    Conflict,
}

public enum ImportMatchedBy
{
    Auto,
    Manual,
}

/// <summary>
/// Suchschlüssel eines Quell-Abbilds (D40): je eigene externe ID einer (<c>tmdb</c>/<c>603</c>), bei Episoden dazu
/// <c>show-&lt;provider&gt;</c> mit <c>&lt;Serien-ID&gt;:&lt;Staffel&gt;:&lt;Episode&gt;:&lt;Ordnung&gt;</c> (D48).
/// Schlüssel <c>(ImportSourceItemId, Provider, Value)</c>, Index <c>(Provider, Value)</c>, FK <c>CASCADE</c>.
/// </summary>
public sealed class ImportSourceItemKey
{
    public Guid ImportSourceItemId { get; set; }

    public required string Provider { get; set; }

    public required string Value { get; set; }
}

/// <summary>
/// Was je Quell-Item und User schon übernommen wurde (D22, D31, D47). Schlüssel <c>(ImportSourceItemId, UserId)</c>.
/// <see cref="Hash"/> <c>null</c> heißt: Zustand beim nächsten Lauf erneut zusammenführen.
/// </summary>
public sealed class ImportRecord
{
    public Guid ImportSourceItemId { get; set; }

    public Guid UserId { get; set; }

    public string? Hash { get; set; }

    public DateTimeOffset ImportedAt { get; set; }

    /// <summary>
    /// <c>max(0, Quell-PlayCount − Import-Events dieser Quelle mit demselben <c>SourceItemKey</c> für den User am Item)</c>,
    /// 0 bei nicht <c>Matched</c> oder <c>MissingSince</c> (D31, D91).
    /// </summary>
    public int ImportedPlayOffset { get; set; }

    /// <summary>
    /// <c>lastPlayedAt</c> aus <see cref="SourceState"/> als Spalte, damit der Neuaufbau von <c>UserItemState.LastPlayedAt</c>
    /// nie im JSON liest (wie der Offset nur bei <c>Matched</c> ohne <c>MissingSince</c> wirksam).
    /// </summary>
    public DateTimeOffset? LastPlayedAt { get; set; }

    /// <summary>Übernommener Zustand mit neutralen Namen (<c>ImportedSourceState</c> als JSON).</summary>
    public string SourceState { get; set; } = "{}";
}

/// <summary>Ein Import-Lauf samt Bericht (JSON). FK <c>ImportSourceId</c> <c>RESTRICT</c>.</summary>
public sealed class ImportRun : Entity
{
    public Guid ImportSourceId { get; set; }

    public Guid? JobId { get; set; }

    public ImportRunTrigger Trigger { get; set; }

    public bool DryRun { get; set; }

    public ImportRunStatus Status { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public string Report { get; set; } = "{}";
}

public enum ImportRunTrigger
{
    Manual,
    Schedule,
    HistorySync,
}

public enum ImportRunStatus
{
    Running,
    Succeeded,
    Failed,
}
