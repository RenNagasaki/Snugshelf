using Snugshelf.Core.Entities;

namespace Snugshelf.Metadata.Providers;

/// <summary>Eine Bildquelle: lokale Datei (<see cref="LocalPath"/>) oder URL aus fremden Daten (<see cref="Url"/>).</summary>
public sealed record ImageCandidate(ImageKind Kind, Uri? Url = null, string? LocalPath = null);

/// <summary>Eine Mitwirkung. <see cref="ProfilePath"/>: TMDB-Pfad des Fotos (<c>/abc.jpg</c>, D124), sonst leer.</summary>
public sealed record CreditRecord(string Name, CreditKind Kind, string? Role, int Order, string? TmdbId = null, string? ProfilePath = null);

/// <summary>
/// Metadaten aus einer Quelle (NFO, TMDB, lokale Dateien), neutral. Die Kette legt sie übereinander: was die erste
/// Quelle hat, gewinnt (<see cref="FillFrom"/>), Listen kommen aus der ersten Quelle, die welche hat.
/// </summary>
public sealed class MetadataRecord
{
    public string? Title { get; set; }

    public string? OriginalTitle { get; set; }

    public string? SortTitle { get; set; }

    public int? Year { get; set; }

    public DateOnly? ReleaseDate { get; set; }

    public string? Summary { get; set; }

    /// <summary>0 bis 100.</summary>
    public int? Rating { get; set; }

    public string? ContentRating { get; set; }

    public TimeSpan? Runtime { get; set; }

    public List<string> Genres { get; } = [];

    public List<string> Tags { get; } = [];

    public string? CollectionName { get; set; }

    public string? CollectionTmdbId { get; set; }

    public List<CreditRecord> Credits { get; } = [];

    /// <summary>Anbieter in Kleinbuchstaben (<c>tmdb</c>, <c>imdb</c>, <c>tvdb</c>) → Wert.</summary>
    public Dictionary<string, string> ExternalIds { get; } = new(StringComparer.Ordinal);

    public List<ImageCandidate> Images { get; } = [];

    /// <summary>Episoden-NFO: Staffel und Folge laut Datei.</summary>
    public int? Season { get; set; }

    public int? Episode { get; set; }

    /// <summary>Nur Serien, aus TMDB <c>status</c> (<see cref="TmdbClient.SeriesStatusOf"/>, Lösch-Regeln, M4).</summary>
    public SeriesStatus? SeriesStatus { get; set; }

    /// <summary>
    /// TMDB <c>original_language</c> as ISO 639-1 (<c>UiLanguages.ToIso6391</c>), <c>null</c> = unknown. Not an external
    /// ID on purpose: it never changes the identity of an item (D162).
    /// </summary>
    public string? OriginalLanguage { get; set; }

    /// <summary>Unabhängige Kopie (Listen neu, Einträge sind unveränderlich), z. B. für den Zwischenspeicher der Netzabrufe.</summary>
    public MetadataRecord Clone()
    {
        var copy = new MetadataRecord();
        copy.FillFrom(this);
        return copy;
    }

    public void FillFrom(MetadataRecord other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Title ??= other.Title;
        OriginalTitle ??= other.OriginalTitle;
        SortTitle ??= other.SortTitle;
        Year ??= other.Year;
        ReleaseDate ??= other.ReleaseDate;
        Summary ??= other.Summary;
        Rating ??= other.Rating;
        ContentRating ??= other.ContentRating;
        Runtime ??= other.Runtime;
        if (Genres.Count == 0)
            Genres.AddRange(other.Genres);
        if (Tags.Count == 0)
            Tags.AddRange(other.Tags);
        if (CollectionName is null)
        {
            CollectionName = other.CollectionName;
            CollectionTmdbId = other.CollectionTmdbId;
        }
        if (Credits.Count == 0)
            Credits.AddRange(other.Credits);
        foreach (var (provider, value) in other.ExternalIds)
            ExternalIds.TryAdd(provider, value);
        // Bilder: alle Kandidaten in Reihenfolge, je Art nimmt der Refresh den ersten, der sich laden lässt.
        Images.AddRange(other.Images);
        Season ??= other.Season;
        Episode ??= other.Episode;
        SeriesStatus ??= other.SeriesStatus;
        OriginalLanguage ??= other.OriginalLanguage;
    }
}
