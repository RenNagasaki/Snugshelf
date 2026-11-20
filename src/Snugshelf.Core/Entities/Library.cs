namespace Snugshelf.Core.Entities;

/// <summary>
/// Eine Bibliothek mit genau einem Typ (ARCHITECTURE §1, DATA_MODEL). Der Typ gehört einem <c>ILibraryTypeHandler</c>
/// (<see cref="Libraries.LibraryTypeNames"/>), typspezifische Einstellungen stehen in <see cref="Settings"/> und prüft der Handler.
/// </summary>
public sealed class Library : Entity, IVersioned
{
    public const int MaxNameLength = 200;

    public required string Name { get; set; }

    /// <summary>Wert aus <see cref="Libraries.LibraryTypeNames"/>, nach dem Anlegen fest.</summary>
    public required string Type { get; set; }

    /// <summary>Land der Altersfreigaben (ISO 3166-1 Alpha-2, z. B. <c>DE</c>), Tabelle je Land (DATA_MODEL „Altersfreigabe“).</summary>
    public string RatingCountry { get; set; } = "US";

    /// <summary>JSON-Objekt, z. B. <c>EpisodeOrdering</c> und <c>FileNumbering</c> bei Serien (D48). Nie danach filtern.</summary>
    public string Settings { get; set; } = "{}";

    /// <summary>Cron-Ausdruck (fünf Felder, <c>Server:TimeZone</c>) für den Voll-Scan, leer = nur manuell, Watcher und Webhook.</summary>
    public string? ScanSchedule { get; set; }

    public Guid? ArrInstanceId { get; set; }

    /// <summary>Bestätigt: keine Vor-Historie (D19). Historien-Regeln greifen erst danach.</summary>
    public DateTimeOffset? HistoryBaselineAt { get; set; }

    /// <summary>Wird gelöscht (D53, Job <c>library-delete</c>): für User unsichtbar, schreibende Anfragen → 409 <c>library.deleting</c>.</summary>
    public DateTimeOffset? DeletingAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public long Version { get; set; }

    public List<LibraryFolder> Folders { get; } = [];
}

/// <summary>Ein Bibliotheksordner (Glossar). Eigene Tabelle, weil danach gefiltert wird.</summary>
public sealed class LibraryFolder : Entity
{
    public const int MaxPathLength = 1024;

    public Guid LibraryId { get; set; }

    /// <summary>Absoluter Pfad im Container, normalisiert ohne abschließenden Trenner.</summary>
    public required string Path { get; set; }

    /// <summary>Setzt erst ein vollständig durchgelaufener Voll-Scan dieses Ordners (ARCHITECTURE §5, Erst-Scan, D19).</summary>
    public DateTimeOffset? InitialScanCompletedAt { get; set; }
}

/// <summary>Zugriff eines Users auf eine Bibliothek (D10). Admins sehen alle Bibliotheken ohne Zeile.</summary>
public sealed class UserLibraryAccess
{
    public Guid UserId { get; set; }

    public Guid LibraryId { get; set; }
}
