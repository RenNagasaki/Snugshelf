using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Abstractions.Catalogue;

/// <summary>
/// A list of a catalogue provider: <see cref="Key"/> and <see cref="LabelKey"/> follow <see cref="ProviderRules.KeyPattern"/>,
/// <see cref="ContentKind"/> is one of <see cref="CatalogueContentKinds"/>, <see cref="Places"/> holds
/// <see cref="CataloguePlaces"/> values (at least one). <see cref="GroupKey"/> gives the "&lt;group&gt;: &lt;list&gt;" title
/// prefix; a <see cref="LibraryFilter"/> limits the list in a library to libraries whose setting matches.
/// </summary>
public sealed record CatalogueList(
    string Key,
    string LabelKey,
    string ContentKind,
    IReadOnlyList<string> Places,
    string? GroupKey = null,
    CatalogueLibraryFilter? LibraryFilter = null);

/// <summary>A library condition: the library setting <see cref="SettingKey"/> must have the boolean <see cref="Value"/> (absent counts as false).</summary>
public sealed record CatalogueLibraryFilter(string SettingKey, bool Value);

/// <summary>Values of <see cref="CatalogueList.ContentKind"/> and <see cref="CatalogueTitle.ContentKind"/>.</summary>
public static class CatalogueContentKinds
{
    public const string Movie = "movie";
    public const string Series = "series";

    public static bool IsKnown(string? value) => value is Movie or Series;
}

/// <summary>Values of <see cref="CatalogueList.Places"/>: Discover, and a library's Stoebern tab.</summary>
public static class CataloguePlaces
{
    public const string Discover = "discover";
    public const string Library = "library";

    public static bool IsKnown(string? value) => value is Discover or Library;
}

/// <summary>A page of a list; <see cref="LibrarySettings"/> is a copy of the library's settings in a library's tab, else <c>null</c>.</summary>
public sealed record CatalogueListQuery
{
    public required string ListKey { get; init; }

    public int Page { get; init; } = 1;

    public required string Language { get; init; }

    public JsonObject? LibrarySettings { get; init; }

    /// <summary>
    /// The IANA id of the server's time zone (contract 1.9.0), for lists that depend on the server's day such as "airing
    /// today"; <c>null</c> = not known, count in UTC.
    /// </summary>
    public string? TimeZone { get; init; }
}

/// <summary>A page of titles; <see cref="TotalPages"/> at least <see cref="Page"/> when titles follow.</summary>
public sealed record CataloguePage(IReadOnlyList<CatalogueTitle> Titles, int Page, int TotalPages);

/// <summary>A title as lists show it; <see cref="Rating"/> 0 to 100, <see cref="PosterKey"/> an image key.</summary>
public sealed record CatalogueTitle(
    string Key,
    string ContentKind,
    string Title,
    int? Year = null,
    string? Summary = null,
    string? PosterKey = null,
    int? Rating = null);

/// <summary>A title asked by key.</summary>
public sealed record CatalogueTitleQuery
{
    public required string Key { get; init; }

    public required string ContentKind { get; init; }

    public required string Language { get; init; }
}

/// <summary>A season of a series title.</summary>
public sealed record CatalogueSeason(int Number, string? Name, int EpisodeCount, DateOnly? AirDate);

/// <summary>
/// A title with what requests and wishes need: <see cref="AlternateIds"/> (provider key to value, e.g. the id a request
/// backend adds the title by), <see cref="IsAnime"/> for backends that treat anime apart, the seasons of a series.
/// </summary>
public sealed record CatalogueTitleInfo
{
    public required CatalogueTitle Title { get; init; }

    public IReadOnlyDictionary<string, string> AlternateIds { get; init; } = new Dictionary<string, string>();

    public bool IsAnime { get; init; }

    public IReadOnlyList<CatalogueSeason> Seasons { get; init; } = [];
}

/// <summary>The detail page of a title: <see cref="RatingCountry"/> picks the content rating, <see cref="VideoLanguages"/> the trailers (ISO 639-1).</summary>
public sealed record CatalogueDetailsQuery
{
    public required string Key { get; init; }

    public required string ContentKind { get; init; }

    public required string Language { get; init; }

    public required string RatingCountry { get; init; }

    public IReadOnlyList<string> VideoLanguages { get; init; } = [];
}

/// <summary>An image of a title's gallery: an image key and the size of the original.</summary>
public sealed record CatalogueImage(string Key, int? Width = null, int? Height = null);

/// <summary>A trailer or teaser: <see cref="Key"/> is the YouTube video id, <see cref="Language"/> ISO 639-1.</summary>
public sealed record CatalogueVideo(string Key, string? Name, string Type, string? Language, bool Official = false, DateTimeOffset? PublishedAt = null);

/// <summary>A person of a title: <see cref="Kind"/> one of <c>MetadataCreditKinds</c>, keys of the provider.</summary>
public sealed record CatalogueCredit(string PersonKey, string Name, string Kind, string? Role, string? PhotoKey = null);

/// <summary>The detail page of a title; <see cref="ContentRating"/> raw for the asked country, <see cref="Rating"/> 0 to 100.</summary>
public sealed record CatalogueTitleDetails
{
    public required CatalogueTitle Title { get; init; }

    public string? OriginalTitle { get; init; }

    public string? Tagline { get; init; }

    public IReadOnlyList<string> Genres { get; init; } = [];

    public int? RuntimeMinutes { get; init; }

    public string? ContentRating { get; init; }

    public int VoteCount { get; init; }

    public bool Adult { get; init; }

    public string? BackdropKey { get; init; }

    public IReadOnlyList<CatalogueImage> Backdrops { get; init; } = [];

    public IReadOnlyList<CatalogueImage> Posters { get; init; } = [];

    public IReadOnlyList<CatalogueVideo> Trailers { get; init; } = [];

    public IReadOnlyList<CatalogueCredit> Cast { get; init; } = [];

    public IReadOnlyList<CatalogueCredit> Crew { get; init; } = [];

    /// <summary>ISO 639-1.</summary>
    public string? OriginalLanguage { get; init; }
}

/// <summary>A person's bio as the person page shows it.</summary>
public sealed record CataloguePerson
{
    public required string Key { get; init; }

    public string? Biography { get; init; }

    public DateOnly? BirthDate { get; init; }

    public DateOnly? DeathDate { get; init; }

    public string? BirthPlace { get; init; }

    public string? KnownFor { get; init; }

    public string? PhotoKey { get; init; }
}

/// <summary>The aired entries of a series asked for (dates in the server's time zone).</summary>
public sealed record CatalogueAiredQuery
{
    public required string Key { get; init; }

    public required DateOnly From { get; init; }

    public required DateOnly To { get; init; }
}

/// <summary>An entry of a series that aired on <see cref="AirDate"/>.</summary>
public sealed record CatalogueAiredEpisode(int SeasonNumber, int EpisodeNumber, DateOnly AirDate);

/// <summary>An exact title search (AniList season titles to catalogue titles).</summary>
public sealed record CatalogueExactSearch
{
    public required string ContentKind { get; init; }

    public required string Title { get; init; }

    public required int Year { get; init; }

    public required string Language { get; init; }
}
