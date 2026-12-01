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

    public const int MaxMatchQueryLength = 520;

    public Guid LibraryId { get; set; }

    /// <summary>Show → Season → Episode. FK <c>RESTRICT</c>, Eltern löscht nur der Purger nach den Kindern.</summary>
    public Guid? ParentId { get; set; }

    public ItemKind Kind { get; set; }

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

    /// <summary>Nur Serien, aus TMDB (Ausnahme „Laufende Serie“ der Lösch-Regeln, D106). Leer = unbekannt.</summary>
    public SeriesStatus? SeriesStatus { get; set; }

    /// <summary>
    /// Titel und Jahr, mit denen der Refresh die TMDB-ID zuletzt gesucht hat (<c>Titel|Jahr</c>, D119). Ändert sich der
    /// Suchbegriff (Parser, NFO), sucht der nächste Refresh neu. Leer = nie gesucht (Match über sichere ID oder vor D119).
    /// </summary>
    public string? MatchQuery { get; set; }

    /// <summary>
    /// Titelmusik eines Films oder einer Serie (D125). <see cref="ThemeSource.Local"/>: <see cref="ThemePath"/> ist der volle
    /// Pfad der Datei im Medienordner, <see cref="ThemeSource.Downloaded"/>: Dateiname unter <c>{Paths:Cache}/themes</c>,
    /// <see cref="ThemeSource.Missing"/>: Download für diesen Dateinamen gescheitert, erneut nur bei einem ausdrücklichen
    /// Refresh. Leer = keine.
    /// </summary>
    public ThemeSource? ThemeSource { get; set; }

    public string? ThemePath { get; set; }

    public long? ThemeSize { get; set; }

    public DateTimeOffset? ThemeUpdatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Herkunft der Titelmusik (als Text gespeichert, D125).</summary>
public enum ThemeSource
{
    Local,
    Downloaded,
    Missing,
}

/// <summary>Status einer Serie (als Text gespeichert).</summary>
public enum SeriesStatus
{
    Continuing,
    Ended,
}

/// <summary>Phase 1: Filme und Serien. Spätere Typen hängen Werte an (als Text gespeichert, keine Migration nötig).</summary>
public enum ItemKind
{
    Movie,
    Show,
    Season,
    Episode,
    Clip,
}

/// <summary>Herkunft von <see cref="Item.AddedAt"/> (D19, ARCHITECTURE §5 „Rangfolge statt Minimum“).</summary>
public enum AddedAtSource
{
    Import,
    Arr,
    Nfo,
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
