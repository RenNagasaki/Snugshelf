namespace Snugshelf.Server.Localization;

/// <summary>
/// Labels of the built-in catalogue providers, their lists and list groups and the attribution (<c>catalogue-lists.json</c>,
/// D169): <c>catalogue_providers.&lt;id&gt;[.&lt;key&gt;]</c>, <c>catalogue_lists.&lt;id&gt;.&lt;labelKey&gt;</c>,
/// <c>catalogue_groups.&lt;id&gt;.&lt;groupKey&gt;</c>.
/// </summary>
public static partial class TextKeys
{
    public const string CatalogueProvidersTmdb = "catalogue_providers.tmdb";
    public const string CatalogueProvidersTmdbAttribution = "catalogue_providers.tmdb.attribution";
    public const string CatalogueGroupsTmdbMovies = "catalogue_groups.tmdb.movies";
    public const string CatalogueGroupsTmdbShows = "catalogue_groups.tmdb.shows";
    public const string CatalogueGroupsTmdbAnime = "catalogue_groups.tmdb.anime";
    public const string CatalogueListsTmdbTrending = "catalogue_lists.tmdb.trending";
    public const string CatalogueListsTmdbPopular = "catalogue_lists.tmdb.popular";
    public const string CatalogueListsTmdbNowPlayingMovie = "catalogue_lists.tmdb.now-playing.movie";
    public const string CatalogueListsTmdbNowPlayingSeries = "catalogue_lists.tmdb.now-playing.series";
    public const string CatalogueListsTmdbUpcomingMovie = "catalogue_lists.tmdb.upcoming.movie";
    public const string CatalogueListsTmdbUpcomingSeries = "catalogue_lists.tmdb.upcoming.series";
    public const string CatalogueListsTmdbTopRated = "catalogue_lists.tmdb.top-rated";
    public const string CatalogueListsTmdbOnTheAir = "catalogue_lists.tmdb.on-the-air";
    public const string CatalogueListsTmdbAiringToday = "catalogue_lists.tmdb.airing-today";
    public const string CatalogueListsTmdbCurrentSeason = "catalogue_lists.tmdb.current-season";

    public static string CatalogueProviderLabel(string id, string? key = null) => "catalogue_providers." + id + (key is null ? "" : "." + key);

    public static string CatalogueListLabel(string id, string labelKey) => "catalogue_lists." + id + "." + labelKey;

    public static string CatalogueGroupLabel(string id, string groupKey) => "catalogue_groups." + id + "." + groupKey;
}
