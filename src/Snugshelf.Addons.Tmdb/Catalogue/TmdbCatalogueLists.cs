using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb;

/// <summary>
/// The lists of the TMDB catalogue (D169 (6)): keys <c>&lt;group&gt;.&lt;list&gt;.&lt;content kind&gt;</c>, groups <c>movies</c>,
/// <c>shows</c>, <c>anime</c>, the anime lists only for libraries with <see cref="AnimeSetting"/> on, the others only without.
/// The order is the order of the views; keys and order are used by clients and never change.
/// </summary>
internal static class TmdbCatalogueLists
{
    /// <summary>The library setting that marks an anime library; <c>snugshelf.video</c> owns and checks it.</summary>
    public const string AnimeSetting = "Anime";

    /// <summary>A list and where <see cref="TmdbClient.DiscoverAsync"/> finds it.</summary>
    public sealed record Entry(CatalogueList List, DiscoverCategory Category, DiscoverList Source);

    private static readonly string[] Both = [CataloguePlaces.Discover, CataloguePlaces.Library];
    private static readonly string[] DiscoverOnly = [CataloguePlaces.Discover];
    private static readonly string[] LibraryOnly = [CataloguePlaces.Library];

    public static IReadOnlyList<Entry> All { get; } =
    [
        Of(DiscoverCategory.Movies, DiscoverList.Trending, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.Popular, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.TopRated, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.NowPlaying, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.Upcoming, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Shows, DiscoverList.Trending, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Shows, DiscoverList.Popular, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Shows, DiscoverList.TopRated, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Shows, DiscoverList.NowPlaying, CatalogueContentKinds.Series, DiscoverOnly),
        Of(DiscoverCategory.Shows, DiscoverList.OnTheAir, CatalogueContentKinds.Series, LibraryOnly),
        Of(DiscoverCategory.Shows, DiscoverList.AiringToday, CatalogueContentKinds.Series, LibraryOnly),
        Of(DiscoverCategory.Shows, DiscoverList.Upcoming, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Trending, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Popular, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Anime, DiscoverList.TopRated, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Anime, DiscoverList.NowPlaying, CatalogueContentKinds.Series, DiscoverOnly),
        Of(DiscoverCategory.Anime, DiscoverList.OnTheAir, CatalogueContentKinds.Series, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.AiringToday, CatalogueContentKinds.Series, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.Upcoming, CatalogueContentKinds.Series, Both),
        Of(DiscoverCategory.Anime, DiscoverList.CurrentSeason, CatalogueContentKinds.Series, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.Trending, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Popular, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.TopRated, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.NowPlaying, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Upcoming, CatalogueContentKinds.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.CurrentSeason, CatalogueContentKinds.Movie, LibraryOnly),
    ];

    private static readonly Dictionary<string, Entry> ByKey = All.ToDictionary(e => e.List.Key, StringComparer.Ordinal);

    public static Entry? Find(string key) => ByKey.GetValueOrDefault(key);

    private static Entry Of(DiscoverCategory category, DiscoverList source, string contentKind, string[] places)
    {
        var group = category switch
        {
            DiscoverCategory.Movies => "movies",
            DiscoverCategory.Shows => "shows",
            _ => "anime",
        };
        var name = source switch
        {
            DiscoverList.Trending => "trending",
            DiscoverList.Popular => "popular",
            DiscoverList.TopRated => "top-rated",
            DiscoverList.NowPlaying => "now-playing",
            DiscoverList.Upcoming => "upcoming",
            DiscoverList.OnTheAir => "on-the-air",
            DiscoverList.AiringToday => "airing-today",
            _ => "current-season",
        };
        var label = source is DiscoverList.NowPlaying or DiscoverList.Upcoming ? $"{name}.{contentKind}" : name;
        var filter = new CatalogueLibraryFilter(AnimeSetting, category == DiscoverCategory.Anime);
        return new Entry(new CatalogueList($"{group}.{name}.{contentKind}", label, contentKind, places, group, filter), category, source);
    }
}
