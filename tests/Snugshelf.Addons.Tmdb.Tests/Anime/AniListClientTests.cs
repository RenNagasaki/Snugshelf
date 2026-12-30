using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>AniList current season (D155 (j)): season rule, paging, rate limit, 429 back-off and outages.</summary>
public sealed class AniListClientTests
{
    private static readonly AnimeSeason Winter = new("WINTER", 2027);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Page(bool hasNext, params int[] ids) =>
        AnimeWeb.Page(hasNext, [.. ids.Select(id => new AniListEntry(id, $"Show {id}", $"Shou {id}", "TV", 2027))]);

    [Theory]
    [InlineData(2026, 12, 1, "WINTER", 2027)]
    [InlineData(2026, 12, 31, "WINTER", 2027)]
    [InlineData(2027, 1, 1, "WINTER", 2027)]
    [InlineData(2027, 2, 28, "WINTER", 2027)]
    [InlineData(2027, 3, 1, "SPRING", 2027)]
    [InlineData(2027, 5, 31, "SPRING", 2027)]
    [InlineData(2027, 6, 1, "SUMMER", 2027)]
    [InlineData(2027, 8, 31, "SUMMER", 2027)]
    [InlineData(2027, 9, 1, "FALL", 2027)]
    [InlineData(2027, 11, 30, "FALL", 2027)]
    public void December_belongs_to_winter_of_the_next_year(int year, int month, int day, string season, int seasonYear) =>
        Assert.Equal(new AnimeSeason(season, seasonYear), AnimeSeasons.Current(new DateOnly(year, month, day)));

    [Fact]
    public async Task A_season_is_read_page_by_page_until_no_next_page()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, Page(true, 1, 2)).On(AnimeWeb.AniListPath, Page(false, 3));

        var entries = await anime.AniList.SeasonAsync(Winter, Ct);

        Assert.Equal([1, 2, 3], entries.Select(e => e.Id));
        Assert.Equal(new AniListEntry(1, "Show 1", "Shou 1", "TV", 2027), entries[0]);
        Assert.All(anime.Web.Requests, r => Assert.Equal(("anilist", HttpMethod.Post, "https://graphql.anilist.co/"), (r.Client, r.Method, r.Address.AbsoluteUri)));
        var bodies = anime.Web.Requests.Select(r => JsonNode.Parse(r.Body)!).ToList();
        Assert.Equal(["WINTER 2027 1 50", "WINTER 2027 2 50"],
            bodies.Select(b => $"{b["variables"]!["season"]} {b["variables"]!["year"]} {b["variables"]!["page"]} {b["variables"]!["perPage"]}"));
        var query = bodies[0]["query"]!.GetValue<string>();
        Assert.Contains("type: ANIME", query, StringComparison.Ordinal);
        Assert.Contains("sort: POPULARITY_DESC", query, StringComparison.Ordinal);
        Assert.Contains("isAdult: false", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paging_stops_after_four_pages()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, Page(true, 1));

        Assert.Equal([1, 1, 1, 1], (await anime.AniList.SeasonAsync(Winter, Ct)).Select(e => e.Id));
        Assert.Equal(4, anime.Web.Requests.Count);
    }

    [Fact]
    public async Task The_year_of_the_season_counts_without_a_start_year()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath,
            """{"data":{"Page":{"media":[{"id":4,"format":"ONA","title":{"romaji":"Yon"},"startDate":{"year":null},"seasonYear":2027},{"title":null}]}}}""");

        Assert.Equal([new AniListEntry(4, null, "Yon", "ONA", 2027)], await anime.AniList.SeasonAsync(Winter, Ct));
    }

    [Fact]
    public async Task A_429_blocks_every_call_for_its_retry_after()
    {
        var anime = new AnimeFixture();
        var start = anime.Clock.GetUtcNow();
        anime.Web.On(AnimeWeb.AniListPath, "", HttpStatusCode.TooManyRequests, ("Retry-After", "30")).On(AnimeWeb.AniListPath, Page(false, 5));

        var refused = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));
        Assert.Equal(("AniList answered 429.", start.AddSeconds(30)), (refused.Message, anime.AniList.BlockedUntil));

        anime.Clock.Advance(TimeSpan.FromSeconds(29));
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));
        Assert.Single(anime.Web.Requests);

        anime.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal([5], (await anime.AniList.SeasonAsync(Winter, Ct)).Select(e => e.Id));
        Assert.Equal(2, anime.Web.Requests.Count);
    }

    [Fact]
    public async Task An_exhausted_rate_limit_keeps_the_pages_read_and_waits_for_the_reset()
    {
        var anime = new AnimeFixture();
        var reset = anime.Clock.GetUtcNow().AddSeconds(45);
        anime.Web
            .On(AnimeWeb.AniListPath, Page(true, 1, 2), HttpStatusCode.OK, ("X-RateLimit-Remaining", "0"),
                ("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)))
            .On(AnimeWeb.AniListPath, Page(false, 3), HttpStatusCode.OK, ("X-RateLimit-Remaining", "88"));

        Assert.Equal([1, 2], (await anime.AniList.SeasonAsync(Winter, Ct)).Select(e => e.Id));
        Assert.Equal(reset, anime.AniList.BlockedUntil);
        await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));

        Assert.Single(anime.Web.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "oops", "AniList answered 500.")]
    [InlineData(HttpStatusCode.OK, "not json", "AniList answered no JSON.")]
    [InlineData(HttpStatusCode.OK, """{"data":{},"data":{}}""", "AniList answered no JSON.")]
    [InlineData(HttpStatusCode.OK, "[]", "AniList answered without data.")]
    [InlineData(HttpStatusCode.OK, """{"data":7}""", "AniList answered without data.")]
    [InlineData(HttpStatusCode.OK, """{"errors":[{"message":"Validation"}],"data":null}""", "AniList answered without data.")]
    public async Task Errors_and_answers_without_data_are_an_outage(HttpStatusCode status, string body, string message)
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, body, status);

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));

        Assert.Equal((message, null), (failure.Message, failure.InnerException));
    }

    [Fact]
    public async Task A_network_error_names_no_address_and_has_no_inner_exception()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, () => throw new HttpRequestException("Connection refused (graphql.anilist.co:443)"));

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));

        Assert.Equal(("AniList is not reachable.", null), (failure.Message, failure.InnerException));
    }

    [Fact]
    public async Task An_answer_over_4_mib_is_an_outage()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.AniListPath, new string(' ', (int)AniListClient.MaxBytes) + Page(false, 1));

        var failure = await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));

        Assert.Equal("The answer of AniList is larger than allowed.", failure.Message);
    }

    [Fact]
    public async Task A_page_without_an_answer_ends_after_20_seconds()
    {
        var anime = new AnimeFixture();
        anime.Web.Hold(AnimeWeb.AniListPath);

        var season = anime.AniList.SeasonAsync(Winter, Ct);
        await anime.Web.ArrivedAsync(Ct);
        anime.Clock.Advance(TimeSpan.FromSeconds(19.9));
        Assert.False(season.IsCompleted);
        anime.Clock.Advance(TimeSpan.FromSeconds(0.1));

        Assert.Equal("AniList did not answer in time.", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => season)).Message);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation()
    {
        var anime = new AnimeFixture();
        anime.Web.Hold(AnimeWeb.AniListPath);
        using var caller = new CancellationTokenSource();

        var season = anime.AniList.SeasonAsync(Winter, caller.Token);
        await anime.Web.ArrivedAsync(Ct);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => season);
    }

    [Fact]
    public async Task A_retry_after_with_a_date_blocks_until_that_date()
    {
        var anime = new AnimeFixture();
        var until = anime.Clock.GetUtcNow().AddMinutes(2);
        anime.Web.On(AnimeWeb.AniListPath, () =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(until);
            return response;
        });

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => anime.AniList.SeasonAsync(Winter, Ct));

        Assert.Equal(until, anime.AniList.BlockedUntil);
    }
}
