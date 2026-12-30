using System.Net;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbAiredEpisodesTests
{
    private static readonly CatalogueAiredQuery Everything = new() { Key = "1", From = DateOnly.MinValue, To = new DateOnly(2026, 12, 29) };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (CatalogueFixture Catalogue, SeasonHandler Handler) Create(int seasons, TimeSpan wait)
    {
        CatalogueFixture? catalogue = null;
        var handler = new SeasonHandler(seasons, wait, () => catalogue!.Clock);
        catalogue = new CatalogueFixture(handler: handler, fireAtOnce: TimeSpan.Zero);
        return (catalogue, handler);
    }

    [Fact]
    public async Task A_series_of_40_slow_seasons_fails_first_and_succeeds_on_the_second_request()
    {
        var wait = TimeSpan.FromSeconds(1.5);
        var (catalogue, handler) = Create(40, wait);

        var first = catalogue.Provider.GetAiredEpisodesAsync(Everything, Ct);
        for (var round = 0; round < 6; round++)
        {
            await handler.WaitingAsync(4, Ct);
            Assert.False(first.IsCompleted);
            catalogue.Clock.Advance(wait);
        }
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => first);
        Assert.Equal(24, handler.TakeAsked().Count);

        var second = catalogue.Provider.GetAiredEpisodesAsync(Everything, Ct);
        for (var round = 0; round < 5; round++)
        {
            await handler.WaitingAsync(4, Ct);
            catalogue.Clock.Advance(wait);
        }

        Assert.Equal(Enumerable.Range(1, 40).Select(n => new CatalogueAiredEpisode(n, 7, SeasonHandler.AirDate(n))), await second);
        Assert.Equal(20, handler.TakeAsked().Count);
        Assert.Equal(4, handler.Peak);
    }

    [Fact]
    public async Task A_season_is_kept_for_30_minutes()
    {
        var (catalogue, handler) = Create(2, TimeSpan.Zero);

        await catalogue.Provider.GetAiredEpisodesAsync(Everything, Ct);
        Assert.Equal(2, handler.TakeAsked().Count);
        catalogue.Clock.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        await catalogue.Provider.GetAiredEpisodesAsync(Everything, Ct);
        Assert.Empty(handler.TakeAsked());
        catalogue.Clock.Advance(TimeSpan.FromSeconds(1));
        await catalogue.Provider.GetAiredEpisodesAsync(Everything, Ct);

        Assert.Equal(["/3/tv/1/season/1", "/3/tv/1/season/2"], handler.TakeAsked().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Above_the_most_seasons_kept_the_oldest_goes()
    {
        var (catalogue, handler) = Create(1, TimeSpan.Zero);
        await catalogue.Seasons.GetAsync("1", [1], Ct);
        await catalogue.Seasons.GetAsync("2", [.. Enumerable.Range(1, TmdbAiredSeasons.Capacity - 1)], Ct);
        handler.TakeAsked();

        await catalogue.Seasons.GetAsync("1", [1], Ct);
        Assert.Empty(handler.TakeAsked());
        await catalogue.Seasons.GetAsync("2", [TmdbAiredSeasons.Capacity], Ct);
        handler.TakeAsked();
        await catalogue.Seasons.GetAsync("1", [1], Ct);

        Assert.Equal(["/3/tv/1/season/1"], handler.TakeAsked());
    }

    [Fact]
    public async Task Only_episodes_inside_the_window_count_and_an_unknown_season_is_empty()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/tv/5", """
            {"id":5,"name":"Show","seasons":[
              {"season_number":0,"episode_count":1,"air_date":"2020-01-01"},
              {"season_number":1,"episode_count":4,"air_date":"2026-12-01"}]}
            """)
            .On("/3/tv/5/season/1", """
            {"episodes":[{"episode_number":1,"air_date":"2026-12-01"},{"episode_number":2,"air_date":"2026-12-08"},
                         {"episode_number":3,"air_date":"2026-12-15"},{"episode_number":4,"air_date":"2026-12-16"}]}
            """);

        var aired = await catalogue.Provider.GetAiredEpisodesAsync(
            new CatalogueAiredQuery { Key = "5", From = new DateOnly(2026, 12, 8), To = new DateOnly(2026, 12, 15) }, Ct);

        Assert.Equal([new CatalogueAiredEpisode(1, 2, new DateOnly(2026, 12, 8)), new CatalogueAiredEpisode(1, 3, new DateOnly(2026, 12, 15))], aired);
    }

    [Fact]
    public async Task An_unknown_series_is_null_and_a_failing_season_an_outage()
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/tv/5", """{"id":5,"name":"Show","seasons":[{"season_number":1,"episode_count":1,"air_date":"2020-01-01"}]}""")
            .On("/3/tv/5/season/1", "", HttpStatusCode.BadGateway);

        Assert.Null(await catalogue.Provider.GetAiredEpisodesAsync(Everything with { Key = "6" }, Ct));
        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => catalogue.Provider.GetAiredEpisodesAsync(Everything with { Key = "5" }, Ct));
        Assert.Equal("TMDB answered 502.", failure.Message);
    }

    [Fact]
    public void Seasons_that_can_hold_an_episode_of_the_window_are_asked()
    {
        TmdbSeason[] seasons =
        [
            new(3, null, 8, new DateOnly(2026, 12, 20)),
            new(0, null, 5, new DateOnly(2015, 1, 1)),
            new(1, null, 10, new DateOnly(2024, 1, 1)),
            new(2, null, 10, new DateOnly(2025, 1, 1)),
            new(4, null, 0, new DateOnly(2026, 12, 21)),
            new(5, null, 3, new DateOnly(2027, 1, 1)),
            new(6, null, 3, null),
        ];

        Assert.Equal([0, 2, 3], TmdbCatalogueProvider.SeasonsFor(seasons, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 29)));
        Assert.Equal([0, 3], TmdbCatalogueProvider.SeasonsFor(seasons, new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 29)));
        Assert.Equal([0, 1, 2, 3], TmdbCatalogueProvider.SeasonsFor(seasons, DateOnly.MinValue, new DateOnly(2026, 12, 29)));
    }
}
