using System.Net;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>TMDB title details and aired episodes for requests (D146).</summary>
public sealed class TmdbTitleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (TmdbClient Client, StubHandler Handler) Create()
    {
        var tmdb = new TmdbFixture();
        return (tmdb.Client, tmdb.Handler);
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

        var title = await client.GetTitleAsync(CatalogueContentKinds.Series, "37854", "de-DE", Ct);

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

        var toons = await client.GetTitleAsync(CatalogueContentKinds.Series, "1", "en-US", Ct);
        var drama = await client.GetTitleAsync(CatalogueContentKinds.Series, "2", "en-US", Ct);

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

        var movie = await client.GetTitleAsync(CatalogueContentKinds.Movie, "129", "en-US", Ct);

        Assert.Equal(("Spirited Away", 2001, (string?)null, (string?)null, true), (movie!.Title, movie.Year, movie.PosterPath, movie.TvdbId, movie.IsAnime));
        Assert.Empty(movie.Seasons);
        Assert.DoesNotContain("append_to_response", handler.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
        Assert.Null(await client.GetTitleAsync(CatalogueContentKinds.Movie, "404", "en-US", Ct));
    }

    [Fact]
    public async Task Episode_air_dates_leave_out_an_episode_without_a_date_or_number()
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

        Assert.Equal(
            [(3, new DateOnly(2019, 4, 28)), (1, new DateOnly(2019, 4, 14)), (2, new DateOnly(2019, 4, 21)), (4, new DateOnly(2019, 5, 5))],
            await client.GetEpisodeAirDatesAsync("1399", 8, Ct));
        Assert.Null(await client.GetEpisodeAirDatesAsync("1399", 9, Ct));
    }

    [Fact]
    public async Task Tmdb_down_is_unavailable()
    {
        var (client, handler) = Create();
        handler.On("/3/tv/5", "", HttpStatusCode.ServiceUnavailable);

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => client.GetTitleAsync(CatalogueContentKinds.Series, "5", "en-US", Ct));
    }
}
