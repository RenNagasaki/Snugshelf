using System.Net;
using Snugshelf.Core.Entities;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Tests;

/// <summary>TMDB title details and aired episodes for requests (D146).</summary>
public sealed class DiscoverTitleTmdbTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        return (new TmdbClient(new HttpClient(handler), "v3key", new ImmediateTimeProvider()), handler);
    }

    [Fact]
    public async Task A_show_has_its_seasons_tvdb_id_and_the_anime_flag()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/37854", """
            {"id": 37854, "name": "One Piece", "first_air_date": "1999-10-20", "overview": "Pirates.", "poster_path": "/op.jpg",
             "original_language": "ja", "genres": [{"id": 10759, "name": "Action"}, {"id": 16, "name": "Animation"}],
             "external_ids": {"tvdb_id": 81797},
             "seasons": [
               {"season_number": 2, "name": "Season 2", "episode_count": 0, "air_date": null},
               {"season_number": 0, "name": "Specials", "episode_count": 5, "air_date": "2000-12-20"},
               {"season_number": 1, "name": "East Blue", "episode_count": 61, "air_date": "1999-10-20"},
               {"name": "no number", "episode_count": 3},
               {"season_number": -1, "name": "bad", "episode_count": 1}]}
            """);

        var title = await client.GetTitleAsync(DiscoverKind.Show, "37854", "de-DE", Ct);

        Assert.NotNull(title);
        Assert.Equal(("One Piece", 1999, "Pirates.", "/op.jpg", "81797", true), (title.Title, title.Year, title.Overview, title.PosterPath, title.TvdbId, title.IsAnime));
        Assert.Equal(
            [new TmdbSeason(0, "Specials", 5, new DateOnly(2000, 12, 20)), new TmdbSeason(1, "East Blue", 61, new DateOnly(1999, 10, 20)), new TmdbSeason(2, "Season 2", 0, null)],
            title.Seasons);
        var query = Uri.UnescapeDataString(handler.Requests[0].RequestUri!.Query);
        Assert.Contains("language=de-DE", query, StringComparison.Ordinal);
        Assert.Contains("append_to_response=external_ids", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Animation_without_japanese_and_japanese_without_animation_are_no_anime()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1", """{"id": 1, "name": "Toons", "original_language": "en", "genres": [{"id": 16}], "external_ids": {"tvdb_id": null}}""");
        handler.On("/3/tv/2", """{"id": 2, "name": "Drama", "original_language": "ja", "genres": [{"id": 18}]}""");

        var toons = await client.GetTitleAsync(DiscoverKind.Show, "1", "en-US", Ct);
        var drama = await client.GetTitleAsync(DiscoverKind.Show, "2", "en-US", Ct);

        Assert.Equal((false, (string?)null), (toons!.IsAnime, toons.TvdbId));
        Assert.Equal((false, (string?)null), (drama!.IsAnime, drama.TvdbId));
        Assert.Empty(toons.Seasons);
    }

    [Fact]
    public async Task A_movie_has_no_seasons_and_no_tvdb_call_and_404_is_null()
    {
        var (client, handler) = Create();
        handler.On("/3/movie/129", """
            {"id": 129, "title": "Spirited Away", "release_date": "2001-07-20", "poster_path": "../x.jpg", "original_language": "ja",
             "genres": [{"id": 16}], "external_ids": {"tvdb_id": 5}}
            """);

        var movie = await client.GetTitleAsync(DiscoverKind.Movie, "129", "en-US", Ct);

        Assert.Equal(("Spirited Away", 2001, (string?)null, (string?)null, true), (movie!.Title, movie.Year, movie.PosterPath, movie.TvdbId, movie.IsAnime));
        Assert.Empty(movie.Seasons);
        Assert.DoesNotContain("append_to_response", handler.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
        Assert.Null(await client.GetTitleAsync(DiscoverKind.Movie, "404", "en-US", Ct));
    }

    [Fact]
    public async Task Aired_episodes_are_those_up_to_today_and_never_without_an_air_date()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/1399/season/8", """
            {"episodes": [
              {"episode_number": 3, "air_date": "2019-04-28"},
              {"episode_number": 1, "air_date": "2019-04-14"},
              {"episode_number": 2, "air_date": "2019-04-21"},
              {"episode_number": 4, "air_date": "2019-05-05"},
              {"episode_number": 5, "air_date": null},
              {"episode_number": 6},
              {"air_date": "2019-04-01"}]}
            """);

        Assert.Equal([1, 2, 3], await client.GetAiredEpisodesAsync("1399", 8, new DateOnly(2019, 4, 28), Ct));
        Assert.Equal([], await client.GetAiredEpisodesAsync("1399", 8, new DateOnly(2019, 4, 13), Ct));
        Assert.Null(await client.GetAiredEpisodesAsync("1399", 9, new DateOnly(2019, 4, 28), Ct));
    }

    [Fact]
    public async Task Tmdb_down_is_unavailable()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/5", "", HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<TmdbUnavailableException>(() => client.GetTitleAsync(DiscoverKind.Show, "5", "en-US", Ct));
    }
}
