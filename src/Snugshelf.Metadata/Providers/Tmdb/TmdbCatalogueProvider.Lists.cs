using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>
/// The lists of the built-in TMDB catalogue (D169 (6)): keys <c>&lt;category&gt;.&lt;list&gt;.&lt;kind&gt;</c>, groups
/// <c>movies</c>, <c>shows</c>, <c>anime</c>, the anime lists only for libraries with <c>Anime</c> on, the others only
/// without. The one mapping table between the legacy triple and the key; the order is the order of the views.
/// </summary>
public static class TmdbCatalogueLists
{
    public sealed record Entry(CatalogueList List, LegacyDiscoverList Legacy);

    private static readonly string[] Both = [CataloguePlaces.Discover, CataloguePlaces.Library];
    private static readonly string[] DiscoverOnly = [CataloguePlaces.Discover];
    private static readonly string[] LibraryOnly = [CataloguePlaces.Library];

    public static IReadOnlyList<Entry> All { get; } =
    [
        Of(DiscoverCategory.Movies, DiscoverList.Trending, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.Popular, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.TopRated, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.NowPlaying, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Movies, DiscoverList.Upcoming, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Shows, DiscoverList.Trending, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Shows, DiscoverList.Popular, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Shows, DiscoverList.TopRated, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Shows, DiscoverList.NowPlaying, DiscoverKind.Show, DiscoverOnly),
        Of(DiscoverCategory.Shows, DiscoverList.OnTheAir, DiscoverKind.Show, LibraryOnly),
        Of(DiscoverCategory.Shows, DiscoverList.AiringToday, DiscoverKind.Show, LibraryOnly),
        Of(DiscoverCategory.Shows, DiscoverList.Upcoming, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Trending, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Popular, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Anime, DiscoverList.TopRated, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Anime, DiscoverList.NowPlaying, DiscoverKind.Show, DiscoverOnly),
        Of(DiscoverCategory.Anime, DiscoverList.OnTheAir, DiscoverKind.Show, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.AiringToday, DiscoverKind.Show, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.Upcoming, DiscoverKind.Show, Both),
        Of(DiscoverCategory.Anime, DiscoverList.CurrentSeason, DiscoverKind.Show, LibraryOnly),
        Of(DiscoverCategory.Anime, DiscoverList.Trending, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Popular, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.TopRated, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.NowPlaying, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.Upcoming, DiscoverKind.Movie, Both),
        Of(DiscoverCategory.Anime, DiscoverList.CurrentSeason, DiscoverKind.Movie, LibraryOnly),
    ];

    private static readonly Dictionary<string, Entry> ByKey = All.ToDictionary(e => e.List.Key, StringComparer.Ordinal);

    public static Entry? Find(string key) => key is null ? null : ByKey.GetValueOrDefault(key);

    /// <summary>
    /// The list key of a legacy triple; the kind counts for anime only (movies are movies, shows are shows). <c>null</c>
    /// for a triple TMDB has no list for (on the air for movies, the current season outside anime).
    /// </summary>
    public static string? KeyOf(DiscoverCategory category, DiscoverList list, DiscoverKind animeKind)
    {
        var kind = category switch { DiscoverCategory.Movies => DiscoverKind.Movie, DiscoverCategory.Shows => DiscoverKind.Show, _ => animeKind };
        return All.FirstOrDefault(e => e.Legacy.Category == category && e.Legacy.List == list && e.Legacy.Kind == kind)?.List.Key;
    }

    private static Entry Of(DiscoverCategory category, DiscoverList list, DiscoverKind kind, string[] places)
    {
        var movie = kind == DiscoverKind.Movie;
        var group = category switch { DiscoverCategory.Movies => "movies", DiscoverCategory.Shows => "shows", _ => "anime" };
        var listName = list switch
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
        var label = list is DiscoverList.NowPlaying or DiscoverList.Upcoming ? listName + (movie ? ".movie" : ".series") : listName;
        var contentKind = movie ? CatalogueContentKinds.Movie : CatalogueContentKinds.Series;
        var filter = new CatalogueLibraryFilter(AnimeLibrarySetting.Key, category == DiscoverCategory.Anime);
        return new Entry(new CatalogueList($"{group}.{listName}.{contentKind}", label, contentKind, places, group, filter), new LegacyDiscoverList(category, list, kind));
    }
}
