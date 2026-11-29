using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;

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
    [InlineData("de-DE", "DE")]
    [InlineData("pt-br", "BR")]
    [InlineData("de", "US")]
    [InlineData("en-US", "US")]
    public void Region_comes_from_the_language(string language, string region) =>
        Assert.Equal(region, DiscoverService.RegionOf(language));

    [Theory]
    [InlineData("550", true)]
    [InlineData(" 550 ", true)]
    [InlineData("0", false)]
    [InlineData("055", false)]
    [InlineData("../1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("1234567890123", false)]
    public void Tmdb_ids_are_plain_positive_numbers(string? value, bool valid) =>
        Assert.Equal(valid, DiscoverService.IsTmdbId(value));
}
