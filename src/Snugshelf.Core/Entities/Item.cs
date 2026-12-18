namespace Snugshelf.Core.Entities;

/// <summary>
/// Ein Eintrag der Hierarchie <c>Library → Item → MediaVersion → MediaFile → MediaStream</c> (DATA_MODEL). Generisch:
/// Was ein Item ist, sagt <see cref="Kind"/>, Typspezifisches steht in <see cref="ExtraJson"/>. Items werden nie hart
/// gelöscht, außer über <c>IItemPurger</c> (D53), entfernte tragen <see cref="RemovedAt"/>.
/// </summary>
public sealed class Item : Entity, IVersioned
{
    public const int MaxTitleLength = 500;

    /// <summary>Gefaltet kann ein Titel länger werden (<c>ß</c> → <c>ss</c>, Ligaturen).</summary>
    public const int MaxSortKeyLength = 1000;

    public const int MaxSearchTextLength = 3000;

    public const int MaxMatchKeyLength = 520;

    public const int MaxAddedAtProviderLength = 100;

    public Guid LibraryId { get; set; }

    /// <summary>Show → Season → Episode. FK <c>RESTRICT</c>, Eltern löscht nur der Purger nach den Kindern.</summary>
    public Guid? ParentId { get; set; }

    public required ItemKind Kind { get; set; }

    public required string Title { get; set; }

    public required string SortTitle { get; set; }

    /// <summary>
    /// <see cref="SortTitle"/> gefaltet (<c>TextKeys.SortKey</c>): Sortierung <c>title</c>, Cursor, A–Z (M2). Setzt nur
    /// der DbContext beim Speichern, nie ein Modul.
    /// </summary>
    public string SortKey { get; set; } = "";

    /// <summary>Gefaltete Titel für den Suchindex (<c>TextKeys.SearchText</c>), gesetzt wie <see cref="SortKey"/>.</summary>
    public string SearchText { get; set; } = "";

    public string? OriginalTitle { get; set; }

    public int? Year { get; set; }

    /// <summary>Folge in der Staffel bzw. Staffelnummer.</summary>
    public int? IndexNumber { get; set; }

    /// <summary>Staffel einer Episode.</summary>
    public int? ParentIndexNumber { get; set; }

    public DateTimeOffset AddedAt { get; set; }

    /// <summary>
    /// Anlage der Zeile (Uhr des Scans, <c>TimeProvider</c>), anders als <see cref="AddedAt"/> nie aus *arr oder MTime.
    /// Grundlage des Zusammenführens nach D67 (Bedingung an die Quelle, <see cref="ReactivatedAt"/>).
    /// </summary>
    public DateTimeOffset CreatedAt { get; set; }

    public AddedAtSource AddedAtSource { get; set; }

    /// <summary>Addon id that provided <see cref="AddedAt"/>, set exactly when <see cref="AddedAtSource"/> is <c>Provider</c>.</summary>
    public string? AddedAtProvider { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateOnly? ReleaseDate { get; set; }

    public string? Summary { get; set; }

    /// <summary>0 bis 100.</summary>
    public int? Rating { get; set; }

    /// <summary>Rohwert der Quelle („FSK 12“, „PG-13“).</summary>
    public string? ContentRating { get; set; }

    /// <summary>Normalisiert 0/6/12/16/18 (Glossar „Altersfreigabe“).</summary>
    public int? AgeRating { get; set; }

    /// <summary>Eigene oder geerbte Stufe, vom Scan materialisiert, damit der Filter nicht die Eltern lesen muss.</summary>
    public int? EffectiveAgeRating { get; set; }

    public TimeSpan? Runtime { get; set; }

    /// <summary>JSON-Liste der festen Felder (UI „Manuell festgelegt“), Refresh überschreibt sie nicht.</summary>
    public string LockedFields { get; set; } = "[]";

    /// <summary>JSON-Objekt, z. B. <c>EpisodeOrdering</c> einer Serie (D48).</summary>
    public string ExtraJson { get; set; } = "{}";

    public DateTimeOffset? RemovedAt { get; set; }

    public DateTimeOffset? ReactivatedAt { get; set; }

    /// <summary>Nur Serien, vom Metadaten-Anbieter (Ausnahme „Laufende Serie“ der Lösch-Regeln, D106). Leer = unbekannt.</summary>
    public SeriesStatus? SeriesStatus { get; set; }

    /// <summary>
    /// Titel und Jahr, mit denen der Refresh den Titel zuletzt beim Metadaten-Anbieter gesucht hat (<c>Titel|Jahr</c>,
    /// D119). Ändert sich der Suchbegriff (Parser, NFO), sucht der nächste Refresh neu. Leer = nie gesucht.
    /// </summary>
    public string? MatchKey { get; set; }

    /// <summary>Original language of the work (ISO 639-1, <c>UiLanguages.ToIso6391</c>), <c>null</c> = unknown.</summary>
    public string? OriginalLanguage { get; set; }

    public long Version { get; set; }
}

/// <summary>Status einer Serie (als Text gespeichert).</summary>
public enum SeriesStatus
{
    Continuing,
    Ended,
}

/// <summary>Herkunft von <see cref="Item.AddedAt"/> (D19, ARCHITECTURE §5 „Rangfolge statt Minimum“).</summary>
public enum AddedAtSource
{
    Import,

    /// <summary>A reliable date of a provider (addon id in <c>Item.AddedAtProvider</c>): *arr <c>dateAdded</c>, NFO.</summary>
    Provider,
    MTime,
    Scan,
}

/// <summary>Externe ID eines Items (<c>tmdb</c>, <c>tvdb</c>, <c>imdb</c> …), eine je Anbieter. Suche über (Provider, Value).</summary>
public sealed class ExternalId
{
    public const int MaxProviderLength = 32;
    public const int MaxValueLength = 200;

    public Guid ItemId { get; set; }

    public required string Provider { get; set; }

    public required string Value { get; set; }
}

/// <summary>Bild eines Items in <c>/cache/images</c> (ARCHITECTURE §5). Größen erzeugt der Server beim Abruf.</summary>
public sealed class ItemImage : Entity
{
    public Guid ItemId { get; set; }

    public ImageKind Kind { get; set; }

    /// <summary>Relativ zu <c>/cache/images</c>.</summary>
    public required string Path { get; set; }

    public string? BlurHash { get; set; }
}

public enum ImageKind
{
    Poster,
    Backdrop,
    Logo,
    Thumb,
}
