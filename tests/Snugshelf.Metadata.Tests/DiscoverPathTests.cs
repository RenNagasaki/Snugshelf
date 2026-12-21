using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests;

/// <summary>Welche TMDB-Liste je Bereich und Liste gefragt wird (D127), Anime als Animation mit japanischer Originalsprache.</summary>
public sealed class DiscoverPathTests
{
    private static readonly DateOnly Today = new(2026, 11, 28);

    [Theory]
    [InlineData(DiscoverCategory.Movies, DiscoverList.Trending, DiscoverKind.Movie, "trending/movie/week")]
    [InlineData(DiscoverCategory.Shows, DiscoverList.Trending, DiscoverKind.Show, "trending/tv/week")]
    // Kinostart in der Region in den letzten 60 Tagen, Erstaufführung höchstens ein Jahr her: movie/now_playing nimmt auch Wiederaufführungen alter Filme.
    [InlineData(DiscoverCategory.Movies, DiscoverList.NowPlaying, DiscoverKind.Movie, "discover/movie?sort_by=popularity.desc&release_date.gte=2026-09-29&release_date.lte=2026-11-28&primary_release_date.gte=2025-11-28&with_release_type=2%7C3&region=DE")]
    // Kinostart in der Region ab heute, Erstaufführung höchstens ein Jahr her: movie/upcoming nimmt auch Wiederaufführungen alter
    // Filme (1993 unter „Demnächst“), die Grenze nur auf die Erstaufführung ließe Festival-Premieren vor dem Kinostart weg.
    [InlineData(DiscoverCategory.Movies, DiscoverList.Upcoming, DiscoverKind.Movie, "discover/movie?sort_by=popularity.desc&release_date.gte=2026-11-28&primary_release_date.gte=2025-11-28&with_release_type=2%7C3&region=DE")]
    [InlineData(DiscoverCategory.Shows, DiscoverList.NowPlaying, DiscoverKind.Show, "tv/on_the_air")]
    [InlineData(DiscoverCategory.Shows, DiscoverList.Upcoming, DiscoverKind.Show, "discover/tv?sort_by=popularity.desc&first_air_date.gte=2026-11-28")]
    [InlineData(DiscoverCategory.Shows, DiscoverList.TopRated, DiscoverKind.Show, "tv/top_rated")]
    [InlineData(DiscoverCategory.Anime, DiscoverList.Popular, DiscoverKind.Show, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc")]
    [InlineData(DiscoverCategory.Anime, DiscoverList.Upcoming, DiscoverKind.Movie, "discover/movie?with_genres=16&with_original_language=ja&sort_by=popularity.desc&primary_release_date.gte=2026-11-28")]
    [InlineData(DiscoverCategory.Anime, DiscoverList.NowPlaying, DiscoverKind.Show, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.lte=2026-11-28&air_date.gte=2026-11-14")]
    public void Path_per_category_and_list(DiscoverCategory category, DiscoverList list, DiscoverKind kind, string expected) =>
        Assert.Equal(expected, TmdbClient.DiscoverPath(category, list, kind, "DE", Today));

    [Theory]
    [InlineData(DiscoverCategory.Shows, DiscoverList.OnTheAir, DiscoverKind.Show, "tv/on_the_air")]
    [InlineData(DiscoverCategory.Shows, DiscoverList.AiringToday, DiscoverKind.Show, "tv/airing_today?timezone=Europe%2FBerlin")]
    [InlineData(DiscoverCategory.Movies, DiscoverList.OnTheAir, DiscoverKind.Movie, null)]
    [InlineData(DiscoverCategory.Movies, DiscoverList.AiringToday, DiscoverKind.Movie, null)]
    [InlineData(DiscoverCategory.Anime, DiscoverList.OnTheAir, DiscoverKind.Show, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=2026-11-28&air_date.lte=2026-12-05")]
    [InlineData(DiscoverCategory.Anime, DiscoverList.AiringToday, DiscoverKind.Show, "discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&air_date.gte=2026-11-28&air_date.lte=2026-11-28&timezone=Europe%2FBerlin")]
    [InlineData(DiscoverCategory.Anime, DiscoverList.OnTheAir, DiscoverKind.Movie, null)]
    [InlineData(DiscoverCategory.Anime, DiscoverList.AiringToday, DiscoverKind.Movie, null)]
    [InlineData(DiscoverCategory.Anime, DiscoverList.CurrentSeason, DiscoverKind.Show, null)]
    [InlineData(DiscoverCategory.Shows, DiscoverList.CurrentSeason, DiscoverKind.Show, null)]
    public void Library_lists_exist_only_for_their_kind(DiscoverCategory category, DiscoverList list, DiscoverKind kind, string? expected) =>
        Assert.Equal(expected, TmdbClient.DiscoverPath(category, list, kind, "DE", Today, "Europe/Berlin"));

    [Theory]
    [InlineData("Europe/Berlin", "2026-11-28T23:30:00Z", "2026-11-29")]
    [InlineData("America/New_York", "2026-11-29T03:30:00Z", "2026-11-28")]
    [InlineData("UTC", "2026-11-28T23:30:00Z", "2026-11-28")]
    [InlineData("Not/AZone", "2026-11-28T23:30:00Z", "2026-11-28")]
    public void Airing_today_counts_the_day_in_the_server_time_zone(string timeZone, string now, string expected) =>
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture),
            TmdbClient.TodayIn(timeZone, DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("de-DE", "DE")]
    [InlineData("pt-br", "BR")]
    [InlineData("de", "US")]
    [InlineData("en-US", "US")]
    public void Region_comes_from_the_language(string language, string region) =>
        Assert.Equal(region, CatalogueContent.RegionOf(language));

    [Theory]
    [InlineData("550", true)]
    [InlineData("123456789012", true)]
    [InlineData("0", false)]
    [InlineData("055", false)]
    [InlineData("0603", false)]
    [InlineData("abc", false)]
    [InlineData("../1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("1234567890123", false)]
    public void Tmdb_ids_are_plain_positive_numbers(string? value, bool valid) =>
        Assert.Equal(valid, TmdbCatalogueProvider.IsTmdbKey(value));
}
