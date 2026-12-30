using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Metadata.Tests.Discover;

public sealed class LegacyDiscoverListsTests
{
    private static readonly (string ListKey, DiscoverCategory Category, DiscoverList List, DiscoverKind Kind)[] Table =
    [
        ("movies.trending.movie", DiscoverCategory.Movies, DiscoverList.Trending, DiscoverKind.Movie),
        ("movies.popular.movie", DiscoverCategory.Movies, DiscoverList.Popular, DiscoverKind.Movie),
        ("movies.top-rated.movie", DiscoverCategory.Movies, DiscoverList.TopRated, DiscoverKind.Movie),
        ("movies.now-playing.movie", DiscoverCategory.Movies, DiscoverList.NowPlaying, DiscoverKind.Movie),
        ("movies.upcoming.movie", DiscoverCategory.Movies, DiscoverList.Upcoming, DiscoverKind.Movie),
        ("shows.trending.series", DiscoverCategory.Shows, DiscoverList.Trending, DiscoverKind.Show),
        ("shows.popular.series", DiscoverCategory.Shows, DiscoverList.Popular, DiscoverKind.Show),
        ("shows.top-rated.series", DiscoverCategory.Shows, DiscoverList.TopRated, DiscoverKind.Show),
        ("shows.now-playing.series", DiscoverCategory.Shows, DiscoverList.NowPlaying, DiscoverKind.Show),
        ("shows.on-the-air.series", DiscoverCategory.Shows, DiscoverList.OnTheAir, DiscoverKind.Show),
        ("shows.airing-today.series", DiscoverCategory.Shows, DiscoverList.AiringToday, DiscoverKind.Show),
        ("shows.upcoming.series", DiscoverCategory.Shows, DiscoverList.Upcoming, DiscoverKind.Show),
        ("anime.trending.series", DiscoverCategory.Anime, DiscoverList.Trending, DiscoverKind.Show),
        ("anime.popular.series", DiscoverCategory.Anime, DiscoverList.Popular, DiscoverKind.Show),
        ("anime.top-rated.series", DiscoverCategory.Anime, DiscoverList.TopRated, DiscoverKind.Show),
        ("anime.now-playing.series", DiscoverCategory.Anime, DiscoverList.NowPlaying, DiscoverKind.Show),
        ("anime.on-the-air.series", DiscoverCategory.Anime, DiscoverList.OnTheAir, DiscoverKind.Show),
        ("anime.airing-today.series", DiscoverCategory.Anime, DiscoverList.AiringToday, DiscoverKind.Show),
        ("anime.upcoming.series", DiscoverCategory.Anime, DiscoverList.Upcoming, DiscoverKind.Show),
        ("anime.current-season.series", DiscoverCategory.Anime, DiscoverList.CurrentSeason, DiscoverKind.Show),
        ("anime.trending.movie", DiscoverCategory.Anime, DiscoverList.Trending, DiscoverKind.Movie),
        ("anime.popular.movie", DiscoverCategory.Anime, DiscoverList.Popular, DiscoverKind.Movie),
        ("anime.top-rated.movie", DiscoverCategory.Anime, DiscoverList.TopRated, DiscoverKind.Movie),
        ("anime.now-playing.movie", DiscoverCategory.Anime, DiscoverList.NowPlaying, DiscoverKind.Movie),
        ("anime.upcoming.movie", DiscoverCategory.Anime, DiscoverList.Upcoming, DiscoverKind.Movie),
        ("anime.current-season.movie", DiscoverCategory.Anime, DiscoverList.CurrentSeason, DiscoverKind.Movie),
    ];

    [Fact]
    public void Every_list_key_and_its_triple_map_to_each_other()
    {
        foreach (var (listKey, category, list, kind) in Table)
        {
            Assert.Equal(new LegacyDiscoverList(category, list, kind), LegacyDiscoverLists.Of(listKey));
            Assert.Equal(listKey, LegacyDiscoverLists.KeyOf(category, list, kind));
        }
    }

    [Fact]
    public void The_kind_counts_for_anime_only_and_every_other_triple_has_no_list()
    {
        foreach (var category in Enum.GetValues<DiscoverCategory>())
        {
            foreach (var list in Enum.GetValues<DiscoverList>())
            {
                foreach (var kind in Enum.GetValues<DiscoverKind>())
                {
                    var expected = Table.SingleOrDefault(t => t.Category == category && t.List == list && (category != DiscoverCategory.Anime || t.Kind == kind)).ListKey;
                    Assert.Equal((category, list, kind, expected), (category, list, kind, LegacyDiscoverLists.KeyOf(category, list, kind)));
                }
            }
        }
    }

    [Theory]
    [InlineData("movies.on-the-air.movie")]
    [InlineData("movies.trending.series")]
    [InlineData("shows.current-season.series")]
    [InlineData("anime.airing-today.movie")]
    [InlineData("Movies.Trending.Movie")]
    [InlineData("movies.trending.show")]
    [InlineData("books.new")]
    [InlineData("")]
    public void A_key_outside_the_table_has_no_triple(string listKey) => Assert.Null(LegacyDiscoverLists.Of(listKey));
}
