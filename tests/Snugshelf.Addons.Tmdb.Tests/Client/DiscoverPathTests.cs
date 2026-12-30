using System.Globalization;
using Snugshelf.Addons.Abstractions.Catalogue;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>Which TMDB list is asked per area and list (D127), anime as animation with Japanese original language.</summary>
public sealed class DiscoverPathTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    [Theory]
    [InlineData(nameof(DiscoverCategory.Movies), nameof(DiscoverList.Trending), CatalogueContentKinds.Movie, "trending/movie/week")]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.Trending), CatalogueContentKinds.Series, "trending/tv/week")]
    // First release at most a year ago: movie/now_playing and movie/upcoming also list re-releases of old movies.
    [InlineData(nameof(DiscoverCategory.Movies), nameof(DiscoverList.NowPlaying), CatalogueContentKinds.Movie, "discover/movie?sort_by=popularity.desc&release_date.gte=2026-09-29&release_date.lte=2026-11-28&primary_release_date.gte=2025-11-28&with_release_type=2%7C3&region=DE")]
    [InlineData(nameof(DiscoverCategory.Movies), nameof(DiscoverList.Upcoming), CatalogueContentKinds.Movie, "discover/movie?sort_by=popularity.desc&release_date.gte=2026-11-28&primary_release_date.gte=2025-11-28&with_release_type=2%7C3&region=DE")]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.NowPlaying), CatalogueContentKinds.Series, "tv/on_the_air")]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.Upcoming), CatalogueContentKinds.Series, "discover/tv?sort_by=popularity.desc&first_air_date.gte=2026-11-28")]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.TopRated), CatalogueContentKinds.Series, "tv/top_rated")]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.Popular), CatalogueContentKinds.Series, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc")]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.Upcoming), CatalogueContentKinds.Movie, "discover/movie?with_genres=16&with_original_language=ja&sort_by=popularity.desc&primary_release_date.gte=2026-11-28")]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.NowPlaying), CatalogueContentKinds.Series, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.lte=2026-11-28&air_date.gte=2026-11-14")]
    public void Path_per_category_and_list(string category, string list, string contentKind, string expected) =>
        Assert.Equal(expected, TmdbClient.DiscoverPath(Enum.Parse<DiscoverCategory>(category), Enum.Parse<DiscoverList>(list), contentKind, "DE", Today));

    [Theory]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.OnTheAir), CatalogueContentKinds.Series, "tv/on_the_air")]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.AiringToday), CatalogueContentKinds.Series, "tv/airing_today?timezone=Europe%2FBerlin")]
    [InlineData(nameof(DiscoverCategory.Movies), nameof(DiscoverList.OnTheAir), CatalogueContentKinds.Movie, null)]
    [InlineData(nameof(DiscoverCategory.Movies), nameof(DiscoverList.AiringToday), CatalogueContentKinds.Movie, null)]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.OnTheAir), CatalogueContentKinds.Series, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=2026-11-28&air_date.lte=2026-12-05")]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.AiringToday), CatalogueContentKinds.Series, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=2026-11-28&air_date.lte=2026-11-28&timezone=Europe%2FBerlin")]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.OnTheAir), CatalogueContentKinds.Movie, null)]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.AiringToday), CatalogueContentKinds.Movie, null)]
    [InlineData(nameof(DiscoverCategory.Anime), nameof(DiscoverList.CurrentSeason), CatalogueContentKinds.Series, null)]
    [InlineData(nameof(DiscoverCategory.Shows), nameof(DiscoverList.CurrentSeason), CatalogueContentKinds.Series, null)]
    public void Library_lists_exist_only_for_their_kind(string category, string list, string contentKind, string? expected) =>
        Assert.Equal(expected, TmdbClient.DiscoverPath(Enum.Parse<DiscoverCategory>(category), Enum.Parse<DiscoverList>(list), contentKind, "DE", Today, "Europe/Berlin"));

    [Theory]
    [InlineData("Europe/Berlin", "2026-11-28T23:30:00Z", "2026-11-29")]
    [InlineData("America/New_York", "2026-11-29T03:30:00Z", "2026-11-28")]
    [InlineData("UTC", "2026-11-28T23:30:00Z", "2026-11-28")]
    [InlineData("Not/AZone", "2026-11-28T23:30:00Z", "2026-11-28")]
    public void Airing_today_counts_the_day_in_the_server_time_zone(string timeZone, string now, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture),
            TmdbClient.TodayIn(timeZone, DateTimeOffset.Parse(now, CultureInfo.InvariantCulture)));
}
