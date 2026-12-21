using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Abstractions.Metadata;

/// <summary>What a metadata provider is asked about one item (built by the host, read-only for the provider).</summary>
public sealed record MetadataQuery
{
    /// <summary>The item kind (<c>movie</c>, <c>show</c>, <c>episode</c>, ...).</summary>
    public required string Kind { get; init; }

    /// <summary>The search title: the earlier providers' title, else the path's, else the item's.</summary>
    public required string Title { get; init; }

    public int? Year { get; init; }

    /// <summary>The metadata language (BCP 47, <c>de-DE</c>).</summary>
    public required string Language { get; init; }

    /// <summary>The library's rating country (ISO 3166-1 alpha-2) for <see cref="MetadataResult.ContentRating"/>.</summary>
    public required string RatingCountry { get; init; }

    /// <summary>External ids the earlier providers and the path tags produced, provider key to value.</summary>
    public IReadOnlyDictionary<string, string> KnownIds { get; init; } = new Dictionary<string, string>();

    /// <summary>The provider's own key of the item (stored or from <see cref="IMetadataProvider.MatchAsync"/>), <c>null</c> when unknown.</summary>
    public string? OwnKey { get; init; }

    /// <summary>Absolute paths of the item's present files (an entry: its own; a container: none).</summary>
    public IReadOnlyList<string> Files { get; init; } = [];

    /// <summary>Absolute paths of the item's folders (a series: its folder; a movie: the folder of its file).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>The library settings (a copy; changing it changes nothing).</summary>
    public JsonObject LibrarySettings { get; init; } = [];
}

/// <summary>A match: the provider's own key and whether the provider found it by title (the term becomes the item's match key).</summary>
public sealed record MetadataMatch(string Key, bool BySearch);

/// <summary>
/// One provider's data for an item; every field is optional, <c>null</c> or an empty list means "nothing to say".
/// The refresh lays the results of the library's providers over each other: an earlier provider wins.
/// </summary>
public sealed record MetadataResult
{
    public string? Title { get; init; }

    public string? OriginalTitle { get; init; }

    public string? SortTitle { get; init; }

    public int? Year { get; init; }

    public DateOnly? ReleaseDate { get; init; }

    public string? Summary { get; init; }

    /// <summary>0 to 100.</summary>
    public int? Rating { get; init; }

    /// <summary>The raw content rating <c>&lt;country&gt;:&lt;value&gt;</c> (<c>DE:12</c>), mapped by the host's age rating tables.</summary>
    public string? ContentRating { get; init; }

    public TimeSpan? Runtime { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public MetadataCollection? Collection { get; init; }

    public IReadOnlyList<MetadataCredit> Credits { get; init; } = [];

    /// <summary>External ids, provider key (lower case) to value; the provider's own key under its provider id.</summary>
    public IReadOnlyDictionary<string, string> ExternalIds { get; init; } = new Dictionary<string, string>();

    /// <summary>Image candidates in preference order; the host takes the first loadable one per kind.</summary>
    public IReadOnlyList<MetadataImage> Images { get; init; } = [];

    /// <summary>For an entry: its group (season) and number as its own data says (an episode NFO).</summary>
    public int? SeasonNumber { get; init; }

    public int? EpisodeNumber { get; init; }

    /// <summary>A series' status, one of <see cref="MetadataSeriesStatuses"/>.</summary>
    public string? SeriesStatus { get; init; }

    /// <summary>The original language as ISO 639-1, <c>null</c> = unknown.</summary>
    public string? OriginalLanguage { get; init; }
}

/// <summary>A collection the item belongs to; <see cref="Key"/> is the provider's key of it, <c>null</c> for a name-only set.</summary>
public sealed record MetadataCollection(string Name, string? Key = null);

/// <summary>
/// A person in the cast or crew: <see cref="Kind"/> one of <see cref="MetadataCreditKinds"/>, <see cref="PersonKey"/> the
/// provider's key of the person (person titles, bio), <see cref="PhotoKey"/> an image key of the provider's images.
/// </summary>
public sealed record MetadataCredit(string Name, string Kind, string? Role, int Order, string? PersonKey = null, string? PhotoKey = null);

/// <summary>
/// An image candidate of <see cref="Kind"/> (<see cref="MetadataImageKinds"/>) with exactly one source: a local file
/// below the item's library folders, a key of the provider's <see cref="IProviderImages"/>, or an absolute http(s) URL
/// the host downloads through its safe downloader.
/// </summary>
public sealed record MetadataImage
{
    public MetadataImage(string kind, string? localPath = null, string? key = null, Uri? url = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        if ((localPath is null ? 0 : 1) + (key is null ? 0 : 1) + (url is null ? 0 : 1) != 1)
            throw new ArgumentException("An image names exactly one of a local path, a provider image key and a URL.");
        if (localPath is not null && !Path.IsPathFullyQualified(localPath))
            throw new ArgumentException("A local image path is absolute.", nameof(localPath));
        if (key is not null && !ProviderRules.IsValidImageKey(key))
            throw new ArgumentException($"An image key matches {ProviderRules.ImageKeyPattern}.", nameof(key));
        if (url is not null && (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)))
            throw new ArgumentException("An image URL is an absolute http or https URL.", nameof(url));
        Kind = kind;
        LocalPath = localPath;
        Key = key;
        Url = url;
    }

    public string Kind { get; }

    public string? LocalPath { get; }

    public string? Key { get; }

    public Uri? Url { get; }
}

/// <summary>An episode ordering of a provider: local <see cref="Name"/> (<see cref="ProviderRules.NamePattern"/>) and its label key.</summary>
public sealed record MetadataOrdering(string Name, string LabelKey);

/// <summary>A season of a series in an ordering.</summary>
public sealed record MetadataSeasonQuery
{
    /// <summary>The provider's own key of the series.</summary>
    public required string SeriesKey { get; init; }

    public required int SeasonNumber { get; init; }

    /// <summary>The local name of one of the provider's <see cref="IMetadataProvider.Orderings"/>.</summary>
    public required string Ordering { get; init; }

    public required string Language { get; init; }

    public required string RatingCountry { get; init; }

    public IReadOnlyDictionary<string, string> KnownIds { get; init; } = new Dictionary<string, string>();

    public JsonObject LibrarySettings { get; init; } = [];
}

/// <summary>A season's own data and its entries by number.</summary>
public sealed record MetadataSeason(MetadataResult Season, IReadOnlyList<MetadataEpisode> Episodes);

/// <summary>An entry of a season, numbered by the asked ordering.</summary>
public sealed record MetadataEpisode(int SeasonNumber, int EpisodeNumber, MetadataResult Data);

/// <summary>A manual search (fix-match).</summary>
public sealed record MetadataSearch
{
    public required string Kind { get; init; }

    public required string Text { get; init; }

    public int? Year { get; init; }

    public required string Language { get; init; }

    /// <summary>The most candidates the host shows.</summary>
    public int Limit { get; init; } = 20;
}

/// <summary>A candidate of a manual search: the provider's own key, texts and an optional poster image key.</summary>
public sealed record MetadataCandidate(string Key, string Title, string? OriginalTitle, int? Year, string? Summary, string? PosterKey = null);

/// <summary>Values of <see cref="MetadataImage.Kind"/>.</summary>
public static class MetadataImageKinds
{
    public const string Poster = "poster";
    public const string Backdrop = "backdrop";
    public const string Logo = "logo";
    public const string Thumb = "thumb";
}

/// <summary>Values of <see cref="MetadataCredit.Kind"/>.</summary>
public static class MetadataCreditKinds
{
    public const string Actor = "actor";
    public const string Director = "director";
    public const string Writer = "writer";
    public const string Producer = "producer";
}

/// <summary>Values of <see cref="MetadataResult.SeriesStatus"/>.</summary>
public static class MetadataSeriesStatuses
{
    public const string Continuing = "continuing";
    public const string Ended = "ended";
}
