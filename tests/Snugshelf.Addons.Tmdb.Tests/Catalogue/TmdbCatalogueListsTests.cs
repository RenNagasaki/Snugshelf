using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

public sealed class TmdbCatalogueListsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CatalogueListQuery Query(string list, int page = 1, string language = "de-DE", string? zone = null) =>
        new() { ListKey = list, Page = page, Language = language, TimeZone = zone };

    [Fact]
    public void The_26_lists_keep_their_order_keys_labels_kinds_groups_places_and_library_conditions()
    {
        Assert.Equal(
            [
                "movies.trending.movie|trending|movie|movies|discover,library|Anime=False",
                "movies.popular.movie|popular|movie|movies|discover,library|Anime=False",
                "movies.top-rated.movie|top-rated|movie|movies|discover,library|Anime=False",
                "movies.now-playing.movie|now-playing.movie|movie|movies|discover,library|Anime=False",
                "movies.upcoming.movie|upcoming.movie|movie|movies|discover,library|Anime=False",
                "shows.trending.series|trending|series|shows|discover,library|Anime=False",
                "shows.popular.series|popular|series|shows|discover,library|Anime=False",
                "shows.top-rated.series|top-rated|series|shows|discover,library|Anime=False",
                "shows.now-playing.series|now-playing.series|series|shows|discover|Anime=False",
                "shows.on-the-air.series|on-the-air|series|shows|library|Anime=False",
                "shows.airing-today.series|airing-today|series|shows|library|Anime=False",
                "shows.upcoming.series|upcoming.series|series|shows|discover,library|Anime=False",
                "anime.trending.series|trending|series|anime|discover,library|Anime=True",
                "anime.popular.series|popular|series|anime|discover,library|Anime=True",
                "anime.top-rated.series|top-rated|series|anime|discover,library|Anime=True",
                "anime.now-playing.series|now-playing.series|series|anime|discover|Anime=True",
                "anime.on-the-air.series|on-the-air|series|anime|library|Anime=True",
                "anime.airing-today.series|airing-today|series|anime|library|Anime=True",
                "anime.upcoming.series|upcoming.series|series|anime|discover,library|Anime=True",
                "anime.current-season.series|current-season|series|anime|library|Anime=True",
                "anime.trending.movie|trending|movie|anime|discover,library|Anime=True",
                "anime.popular.movie|popular|movie|anime|discover,library|Anime=True",
                "anime.top-rated.movie|top-rated|movie|anime|discover,library|Anime=True",
                "anime.now-playing.movie|now-playing.movie|movie|anime|discover,library|Anime=True",
                "anime.upcoming.movie|upcoming.movie|movie|anime|discover,library|Anime=True",
                "anime.current-season.movie|current-season|movie|anime|library|Anime=True",
            ],
            new CatalogueFixture().Provider.Lists.Select(l =>
                $"{l.Key}|{l.LabelKey}|{l.ContentKind}|{l.GroupKey}|{string.Join(',', l.Places)}|{l.LibraryFilter!.SettingKey}={l.LibraryFilter.Value}"));
    }

    [Theory]
    [InlineData("movies.popular.movie", "de-DE", "/3/movie/popular?language=de-DE&page=1&api_key=v3key")]
    [InlineData("shows.on-the-air.series", "de-DE", "/3/tv/on_the_air?language=de-DE&page=1&api_key=v3key")]
    [InlineData("anime.popular.movie", "de-DE", "/3/discover/movie?with_genres=16&with_original_language=ja&sort_by=popularity.desc&language=de-DE&page=1&api_key=v3key")]
    [InlineData("anime.popular.series", "de-DE", "/3/discover/tv?with_genres=16&with_original_language=ja&sort_by=popularity.desc&language=de-DE&page=1&api_key=v3key")]
    [InlineData("movies.upcoming.movie", "pt-br", "/3/discover/movie?sort_by=popularity.desc&release_date.gte=2026-12-29&primary_release_date.gte=2025-12-29&with_release_type=2%7C3&region=BR&language=pt-br&page=1&api_key=v3key")]
    [InlineData("movies.upcoming.movie", "de", "/3/discover/movie?sort_by=popularity.desc&release_date.gte=2026-12-29&primary_release_date.gte=2025-12-29&with_release_type=2%7C3&region=US&language=de&page=1&api_key=v3key")]
    public async Task A_list_asks_its_path_in_the_language_and_its_region(string list, string language, string expected)
    {
        var catalogue = new CatalogueFixture();

        await catalogue.Provider.ListAsync(Query(list, language: language), Ct);

        Assert.Equal(expected, Assert.Single(catalogue.Handler.Requests).RequestUri!.PathAndQuery);
    }

    [Theory]
    [InlineData("shows.airing-today.series", null, "/3/tv/airing_today?timezone=UTC&")]
    [InlineData("shows.airing-today.series", "Europe/Berlin", "/3/tv/airing_today?timezone=Europe%2FBerlin&")]
    [InlineData("anime.airing-today.series", null, "&air_date.gte=2026-12-29&air_date.lte=2026-12-29&timezone=UTC&")]
    [InlineData("anime.airing-today.series", "Pacific/Kiritimati", "&air_date.gte=2026-12-30&air_date.lte=2026-12-30&timezone=Pacific%2FKiritimati&")]
    public async Task Airing_today_counts_in_the_zone_of_the_query_and_in_utc_without_one(string list, string? zone, string expected)
    {
        var catalogue = new CatalogueFixture();

        await catalogue.Provider.ListAsync(Query(list, zone: zone), Ct);

        Assert.Contains(expected, Assert.Single(catalogue.Handler.Requests).RequestUri!.PathAndQuery, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 2)]
    [InlineData(501, 500)]
    public async Task A_page_maps_its_titles_and_stays_between_1_and_500(int asked, int page)
    {
        var catalogue = new CatalogueFixture();
        catalogue.Handler.On("/3/movie/popular", """
            {"total_pages":900,"results":[{"id":603,"title":"The Matrix","release_date":"1999-03-30","overview":"Neo.","poster_path":"/p.jpg","vote_average":8.2,"vote_count":10}]}
            """);

        var found = (await catalogue.Provider.ListAsync(Query("movies.popular.movie", asked), Ct))!;

        Assert.Equal([new CatalogueTitle("603", "movie", "The Matrix", 1999, "Neo.", "p.jpg", 82)], found.Titles);
        Assert.Equal((page, 500), (found.Page, found.TotalPages));
        Assert.Contains($"&page={page}&", Assert.Single(catalogue.Handler.Requests).RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_list_is_null_and_asks_nothing()
    {
        var catalogue = new CatalogueFixture();

        Assert.Null(await catalogue.Provider.ListAsync(Query("movies.on-the-air.movie"), Ct));
        Assert.Empty(catalogue.Handler.Requests);
    }

    [Fact]
    public async Task A_silent_tmdb_ends_a_list_after_14_seconds()
    {
        var silent = new SilentHandler();
        var catalogue = new CatalogueFixture(handler: silent);

        var list = catalogue.Provider.ListAsync(Query("movies.popular.movie"), Ct);
        await silent.NextRequestAsync(Ct);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(13.9));
        Assert.False(list.IsCompleted);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(0.1));

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => list);
    }

    [Fact]
    public async Task The_current_season_is_one_page_of_the_titles_of_its_kind()
    {
        var season = new FakeSeason(Task.FromResult<IReadOnlyList<TmdbDiscoverItem>>([new TmdbDiscoverItem("series", "7", "Frieren", 2023, null, "/f.jpg", 90)]));
        var catalogue = new CatalogueFixture(season: season);

        var first = (await catalogue.Provider.ListAsync(Query("anime.current-season.series"), Ct))!;
        var second = (await catalogue.Provider.ListAsync(Query("anime.current-season.series", 2), Ct))!;

        Assert.Equal([new CatalogueTitle("7", "series", "Frieren", 2023, null, "f.jpg", 90)], first.Titles);
        Assert.Equal((1, 1), (first.Page, first.TotalPages));
        Assert.Equal((0, 2, 1), (second.Titles.Count, second.Page, second.TotalPages));
        Assert.Equal([("series", "de-DE")], season.Asked);
        Assert.Empty(catalogue.Handler.Requests);
    }

    [Fact]
    public async Task A_season_without_titles_has_no_page()
    {
        var season = new FakeSeason(Task.FromResult<IReadOnlyList<TmdbDiscoverItem>>([]));

        var found = (await new CatalogueFixture(season: season).Provider.ListAsync(Query("anime.current-season.movie", language: "en-US"), Ct))!;

        Assert.Equal((0, 1, 0), (found.Titles.Count, found.Page, found.TotalPages));
        Assert.Equal([("movie", "en-US")], season.Asked);
    }

    [Fact]
    public async Task A_request_stops_waiting_for_the_season_after_14_seconds_and_a_later_one_gets_it()
    {
        var load = new TaskCompletionSource<IReadOnlyList<TmdbDiscoverItem>>();
        var catalogue = new CatalogueFixture(season: new FakeSeason(load.Task));

        var first = catalogue.Provider.ListAsync(Query("anime.current-season.series"), Ct);
        catalogue.Clock.Advance(TimeSpan.FromSeconds(14));
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => first);
        load.SetResult([new TmdbDiscoverItem("series", "7", "Frieren", 2023, null, null, null)]);

        Assert.Equal("7", Assert.Single((await catalogue.Provider.ListAsync(Query("anime.current-season.series"), Ct))!.Titles).Key);
    }

    /// <summary>One shared load; a waiting request ends with its own token.</summary>
    private sealed class FakeSeason(Task<IReadOnlyList<TmdbDiscoverItem>> load) : IAnimeCurrentSeason
    {
        public List<(string ContentKind, string Language)> Asked { get; } = [];

        public Task<IReadOnlyList<TmdbDiscoverItem>> GetAsync(string contentKind, string language, CancellationToken cancellationToken)
        {
            Asked.Add((contentKind, language));
            return load.WaitAsync(cancellationToken);
        }
    }
}
