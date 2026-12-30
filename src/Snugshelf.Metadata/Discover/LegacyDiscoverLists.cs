using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// The list names of <c>GET /discover?category=&amp;list=&amp;kind=</c> from before catalogue lists (D169 (6)), part of the
/// Discover API: a triple is the list key <c>&lt;category&gt;.&lt;list&gt;.&lt;content kind&gt;</c> of the provider <c>tmdb</c>.
/// </summary>
public static class LegacyDiscoverLists
{
    private static readonly (DiscoverCategory Category, string Name)[] Categories =
        [(DiscoverCategory.Movies, "movies"), (DiscoverCategory.Shows, "shows"), (DiscoverCategory.Anime, "anime")];

    private static readonly (DiscoverList List, string Name)[] Lists =
    [
        (DiscoverList.Trending, "trending"),
        (DiscoverList.Popular, "popular"),
        (DiscoverList.TopRated, "top-rated"),
        (DiscoverList.NowPlaying, "now-playing"),
        (DiscoverList.Upcoming, "upcoming"),
        (DiscoverList.OnTheAir, "on-the-air"),
        (DiscoverList.AiringToday, "airing-today"),
        (DiscoverList.CurrentSeason, "current-season"),
    ];

    private static readonly (DiscoverKind Kind, string Name)[] Kinds =
        [(DiscoverKind.Movie, CatalogueContentKinds.Movie), (DiscoverKind.Show, CatalogueContentKinds.Series)];

    private static readonly Dictionary<LegacyDiscoverList, string> ByTriple =
        (from category in Categories
         from list in Lists
         from kind in Kinds
         let triple = new LegacyDiscoverList(category.Category, list.List, kind.Kind)
         where Exists(triple)
         select (Triple: triple, ListKey: $"{category.Name}.{list.Name}.{kind.Name}")).ToDictionary(e => e.Triple, e => e.ListKey);

    private static readonly Dictionary<string, LegacyDiscoverList> ByListKey =
        ByTriple.ToDictionary(e => e.Value, e => e.Key, StringComparer.Ordinal);

    /// <summary>The triple of a list key, <c>null</c> for a key no triple stands for.</summary>
    public static LegacyDiscoverList? Of(string listKey)
    {
        ArgumentNullException.ThrowIfNull(listKey);
        return ByListKey.GetValueOrDefault(listKey);
    }

    /// <summary>
    /// The list key of a triple; the kind counts for anime only (movies are movies, shows are shows). <c>null</c> for a
    /// triple without a list (on the air for movies, the current season outside anime).
    /// </summary>
    public static string? KeyOf(DiscoverCategory category, DiscoverList list, DiscoverKind animeKind)
    {
        var kind = category switch { DiscoverCategory.Movies => DiscoverKind.Movie, DiscoverCategory.Shows => DiscoverKind.Show, _ => animeKind };
        return ByTriple.GetValueOrDefault(new LegacyDiscoverList(category, list, kind));
    }

    private static bool Exists(LegacyDiscoverList triple) => triple switch
    {
        { Category: DiscoverCategory.Movies, Kind: not DiscoverKind.Movie } or { Category: DiscoverCategory.Shows, Kind: not DiscoverKind.Show } => false,
        { List: DiscoverList.OnTheAir or DiscoverList.AiringToday } => triple.Kind == DiscoverKind.Show,
        { List: DiscoverList.CurrentSeason } => triple.Category == DiscoverCategory.Anime,
        _ => true,
    };
}
