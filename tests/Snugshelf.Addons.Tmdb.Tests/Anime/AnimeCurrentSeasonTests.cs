using System.Net;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>One load per season and language, shared, kept and independent of the requests; matching of the entries.</summary>
public sealed class AnimeCurrentSeasonTests
{
    private const string German = "de-DE";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A season with the mapped series 100 and the mapped movie 200.</summary>
    private static AnimeFixture WithMapping(RecordingLogs? logs = null)
    {
        var anime = new AnimeFixture(logs);
        anime.Store.Put("anime-mapping/1", """{"1":"tv:100"}""");
        anime.Store.Put("anime-mapping/2", """{"2":"movie:200"}""");
        anime.Web.On("/3/tv/100", """{"id":100,"name":"Serie","first_air_date":"2027-01-05"}""")
            .On("/3/movie/200", """{"id":200,"title":"Film","release_date":"2027-01-20"}""");
        return anime;
    }

    private static readonly string TwoEntries = AnimeWeb.Page(false, new AniListEntry(1, "Series", null, "TV", 2027), new AniListEntry(2, "Movie", null, "MOVIE", 2027));

    private static IEnumerable<string> Ids(IReadOnlyList<TmdbDiscoverItem> items) => items.Select(i => $"{i.ContentKind} {i.TmdbId}");

    [Fact]
    public async Task Two_waiting_requests_share_one_load()
    {
        var anime = WithMapping();
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries).Hold(AnimeWeb.AniListPath);

        var series = anime.Season.GetAsync("series", German, Ct);
        await anime.Web.ArrivedAsync(Ct);
        var movies = anime.Season.GetAsync("movie", German, Ct);
        anime.Web.Release(AnimeWeb.AniListPath);

        Assert.Equal([new TmdbDiscoverItem("series", "100", "Serie", 2027, null, null, null)], await series);
        Assert.Equal([new TmdbDiscoverItem("movie", "200", "Film", 2027, null, null, null)], await movies);
        Assert.Equal((1, 1, 1), (anime.Web.CountOf(AnimeWeb.AniListPath), anime.Web.CountOf("/3/tv/100"), anime.Web.CountOf("/3/movie/200")));
        Assert.Contains("\"WINTER\",\"year\":2027", anime.Web.Requests[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_language_has_its_own_load()
    {
        var anime = WithMapping();
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries);

        await anime.Season.GetAsync("series", German, Ct);
        await anime.Season.GetAsync("series", "en-US", Ct);
        await anime.Season.GetAsync("series", German, Ct);

        Assert.Equal(["?language=de-DE&api_key=v3key", "?language=en-US&api_key=v3key"],
            anime.Web.Requests.Where(r => r.Address.AbsolutePath == "/3/tv/100").Select(r => r.Address.Query));
        Assert.Equal(2, anime.Web.CountOf(AnimeWeb.AniListPath));
    }

    [Fact]
    public async Task A_cancelled_request_ends_only_its_own_wait()
    {
        var anime = WithMapping();
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries).Hold(AnimeWeb.AniListPath);
        using var caller = new CancellationTokenSource();

        var cancelled = anime.Season.GetAsync("series", German, caller.Token);
        await anime.Web.ArrivedAsync(Ct);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        var later = anime.Season.GetAsync("series", German, Ct);
        anime.Web.Release(AnimeWeb.AniListPath);

        Assert.Equal(["series 100"], Ids(await later));
        Assert.Equal(1, anime.Web.CountOf(AnimeWeb.AniListPath));
    }

    [Fact]
    public async Task A_load_longer_than_the_budget_is_an_outage_first_and_then_a_list_from_the_same_load()
    {
        var anime = WithMapping();
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries).Hold("/3/tv/100");
        var query = new CatalogueListQuery { ListKey = "anime.current-season.series", Page = 1, Language = German };

        var first = anime.Provider.ListAsync(query, Ct);
        await anime.Web.ArrivedAsync(Ct);
        anime.Clock.Advance(TimeSpan.FromSeconds(13.9));
        Assert.False(first.IsCompleted);
        anime.Clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.Equal("The service did not answer in time.", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => first)).Message);
        anime.Web.Release("/3/tv/100");
        var second = await anime.Provider.ListAsync(query, Ct);
        var movies = await anime.Provider.ListAsync(query with { ListKey = "anime.current-season.movie" }, Ct);

        Assert.Equal([new CatalogueTitle("100", "series", "Serie", 2027)], second!.Titles);
        Assert.Equal([new CatalogueTitle("200", "movie", "Film", 2027)], movies!.Titles);
        Assert.Equal((1, 1), (anime.Web.CountOf(AnimeWeb.AniListPath), anime.Web.CountOf("/3/tv/100")));
    }

    [Fact]
    public async Task A_list_with_a_mapping_is_kept_6_hours()
    {
        var anime = WithMapping();
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries);

        await anime.Season.GetAsync("series", German, Ct);
        anime.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        await anime.Season.GetAsync("series", German, Ct);
        Assert.Equal(1, anime.Web.CountOf(AnimeWeb.AniListPath));
        anime.Clock.Advance(TimeSpan.FromSeconds(1));
        await anime.Season.GetAsync("series", German, Ct);

        Assert.Equal(2, anime.Web.CountOf(AnimeWeb.AniListPath));
    }

    [Fact]
    public async Task Without_a_mapping_the_title_search_answers_alone_and_the_list_is_kept_10_minutes()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, AnimeWeb.Page(false, new AniListEntry(1, "Series", null, "TV", 2027)))
            .On("/3/search/tv", """{"results":[{"id":77,"name":"Series","first_air_date":"2027-01-06"}]}""")
            .On("/3/tv/100", """{"id":100,"name":"Mapped","first_air_date":"2027-01-05"}""");

        Assert.Equal(["series 77"], Ids(await anime.Season.GetAsync("series", German, Ct)));
        anime.Store.Put("anime-mapping/1", """{"1":"tv:100"}""");
        anime.Clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.Equal(["series 77"], Ids(await anime.Season.GetAsync("series", German, Ct)));
        anime.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["series 100"], Ids(await anime.Season.GetAsync("series", German, Ct)));
        Assert.Equal(2, anime.Web.CountOf(AnimeWeb.AniListPath));
    }

    [Fact]
    public async Task A_failed_load_is_not_kept_and_names_no_address()
    {
        var logs = new RecordingLogs();
        var anime = WithMapping(logs);
        anime.Web.On(AnimeWeb.AniListPath, () => throw new HttpRequestException("Connection refused (graphql.anilist.co:443)")).On(AnimeWeb.AniListPath, TwoEntries);

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.Season.GetAsync("series", German, Ct));

        Assert.Equal(("AniList is not reachable.", null), (failure.Message, failure.InnerException));
        Assert.Equal(["The current anime season could not be loaded: AniList is not reachable."], logs.Lines.Select(l => l.Text));
        Assert.Equal(["series 100"], Ids(await anime.Season.GetAsync("series", German, Ct)));
    }

    [Fact]
    public async Task An_outage_of_tmdb_fails_the_load_and_shows_no_key()
    {
        var logs = new RecordingLogs();
        var anime = new AnimeFixture(logs);
        anime.Web.On(AnimeWeb.AniListPath, AnimeWeb.Page(false, new AniListEntry(1, "Series", null, "TV", 2027))).On("/3/search/tv", "", HttpStatusCode.Unauthorized);

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.Season.GetAsync("series", German, Ct));

        Assert.Equal(("TMDB answered 401.", null), (failure.Message, failure.InnerException));
        Assert.Equal(["The current anime season could not be loaded: TMDB answered 401."], logs.Lines.Select(l => l.Text));
    }

    [Fact]
    public async Task An_unexpected_failure_is_an_outage_too_and_its_message_stays_out_of_the_log()
    {
        var logs = new RecordingLogs();
        var anime = WithMapping(logs);
        anime.Web.On(AnimeWeb.AniListPath, TwoEntries);
        anime.Store.Failure = new InvalidOperationException("https://example.org/?api_key=v3key");

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.Season.GetAsync("series", German, Ct));
        anime.Store.Failure = null;

        Assert.Equal(("The current season could not be loaded.", null), (failure.Message, failure.InnerException));
        Assert.Contains(logs.Lines, l => l.Text.Contains("System.InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, l => l.Text.Contains("v3key", StringComparison.Ordinal));
        Assert.Equal(["series 100"], Ids(await anime.Season.GetAsync("series", German, Ct)));
    }

    [Fact]
    public async Task A_load_ends_after_3_minutes()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, AnimeWeb.Page(false, [.. Enumerable.Range(1, 80).Select(n => new AniListEntry(n, $"Show {n}", null, "TV", 2027))]));
        anime.Web.Wait = (path, token) => path == AnimeWeb.AniListPath ? Task.CompletedTask : Task.Delay(TimeSpan.FromSeconds(12), anime.Clock, token);

        var season = anime.Season.GetAsync("series", German, Ct);
        for (var round = 0; round < 14; round++)
        {
            await anime.Web.ArrivedAsync(Ct, 4);
            anime.Clock.Advance(TimeSpan.FromSeconds(12));
        }
        await anime.Web.ArrivedAsync(Ct, 4);
        anime.Clock.Advance(TimeSpan.FromSeconds(11.9));
        Assert.False(season.IsCompleted);
        anime.Clock.Advance(TimeSpan.FromSeconds(0.1));

        Assert.Equal("The current season did not load in time.", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => season)).Message);
        Assert.Equal(60, anime.Web.CountOf("/3/search/tv"));
    }

    [Fact]
    public async Task Dispose_cancels_the_load_and_waits_for_its_end()
    {
        var anime = WithMapping();
        anime.Web.Hold(AnimeWeb.AniListPath);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        anime.Web.OnCancelled = () =>
        {
            cancelled.SetResult();
            return end.Task;
        };

        var waiting = anime.Season.GetAsync("series", German, Ct);
        await anime.Web.ArrivedAsync(Ct);
        var dispose = anime.Season.DisposeAsync().AsTask();
        await cancelled.Task.WaitAsync(Ct);
        Assert.False(dispose.IsCompleted);
        end.SetResult();
        await dispose;

        Assert.Equal("The addon is stopping.", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => waiting)).Message);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.Season.GetAsync("series", German, Ct));
        Assert.Equal(1, anime.Web.CountOf(AnimeWeb.AniListPath));
        await anime.Season.DisposeAsync();
    }

    [Fact]
    public async Task Entries_come_through_the_mapping_or_by_title_and_exact_year_without_misses_and_duplicates()
    {
        var anime = new AnimeFixture();
        anime.Store.Put("anime-mapping/1", """{"1":"tv:30991"}""");
        anime.Store.Put("anime-mapping/2", """{"2":"movie:149"}""");
        anime.Store.Put("anime-mapping/3", """{"3":"4242"}""");
        anime.Store.Put("anime-mapping/9", """{"9":"tv:30991"}""");
        anime.Web
            .On("/3/tv/30991", """{"id":30991,"name":"Mapped","first_air_date":"2026-10-03","poster_path":"/m.jpg","vote_average":8.1,"vote_count":40}""")
            .On("/3/movie/149", """{"id":149,"title":"Film","release_date":"2027-01-20"}""")
            .On("/3/tv/4242", """{"id":4242,"name":"Plain","first_air_date":"2027-01-04"}""")
            .On("/3/search/tv", """
                {"results":[{"id":77,"name":"Searched","first_air_date":"2026-01-01"},{"id":78,"name":"Searched","first_air_date":"2027-01-06"},
                            {"id":79,"name":"Other","first_air_date":"2027-01-06"}]}
                """)
            .On(AnimeWeb.AniListPath, AnimeWeb.Page(false,
                new AniListEntry(1, "Mapped", null, "TV", 2026),
                new AniListEntry(5, "Unknown", "Searched", "TV_SHORT", 2027),
                new AniListEntry(2, null, "Eiga", "MOVIE", 2027),
                new AniListEntry(6, "Searched", null, "TV", 2025),
                new AniListEntry(3, "Plain", null, "ONA", 2027),
                new AniListEntry(9, "Mapped again", null, "TV", 2027),
                new AniListEntry(10, "Clip", null, "MUSIC", 2027),
                new AniListEntry(11, "No year", null, "TV", null)));

        Assert.Equal(
            [
                new TmdbDiscoverItem("series", "30991", "Mapped", 2026, null, "/m.jpg", 81),
                new TmdbDiscoverItem("series", "78", "Searched", 2027, null, null, null),
                new TmdbDiscoverItem("series", "4242", "Plain", 2027, null, null, null),
            ],
            await anime.Season.GetAsync("series", German, Ct));
        Assert.Equal([new TmdbDiscoverItem("movie", "149", "Film", 2027, null, null, null)], await anime.Season.GetAsync("movie", German, Ct));
        Assert.DoesNotContain(anime.Web.Requests, r => r.Address.Query.Contains("Clip", StringComparison.Ordinal) || r.Address.Query.Contains("No%20year", StringComparison.Ordinal));
    }
}
