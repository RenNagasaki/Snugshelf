using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Metadata.Anime;

namespace Snugshelf.Metadata.Tests.Anime;

/// <summary>AniList current season (D155 (j)): season rule, recorded answers, paging, rate limit and 429 back-off.</summary>
public sealed class AniListClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Noon = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static string Page(bool hasNext, params int[] ids)
    {
        var media = ids.Select(id => new JsonObject
        {
            ["id"] = id, ["format"] = "TV", ["title"] = new JsonObject { ["english"] = $"Show {id}", ["romaji"] = $"Shou {id}" },
            ["startDate"] = new JsonObject { ["year"] = 2027 }, ["seasonYear"] = 2027,
        });
        return new JsonObject
        {
            ["data"] = new JsonObject
            {
                ["Page"] = new JsonObject { ["pageInfo"] = new JsonObject { ["hasNextPage"] = hasNext }, ["media"] = new JsonArray([.. media]) },
            },
        }.ToJsonString();
    }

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
        var answers = new RecordedAnswers().Then(HttpStatusCode.OK, Page(true, 1, 2)).Then(HttpStatusCode.OK, Page(false, 3));
        var client = new AniListClient(new HandlerFactory(answers), new ManualClock(Noon));

        var entries = await client.SeasonAsync(new AnimeSeason("WINTER", 2027), Ct);

        Assert.Equal([1, 2, 3], entries.Select(e => e.Id));
        Assert.Equal(new AniListEntry(1, "Show 1", "Shou 1", "TV", 2027), entries[0]);
        Assert.All(answers.Urls, u => Assert.Equal(AniListClient.Endpoint, u));
        var variables = answers.Bodies.Select(b => JsonNode.Parse(b)!["variables"]!).ToList();
        Assert.Equal(["WINTER", "WINTER"], variables.Select(v => v["season"]!.GetValue<string>()));
        Assert.Equal([2027, 2027], variables.Select(v => v["year"]!.GetValue<int>()));
        Assert.Equal([1, 2], variables.Select(v => v["page"]!.GetValue<int>()));
        var query = JsonNode.Parse(answers.Bodies[0])!["query"]!.GetValue<string>();
        Assert.Contains("type: ANIME", query, StringComparison.Ordinal);
        Assert.Contains("sort: POPULARITY_DESC", query, StringComparison.Ordinal);
        Assert.Contains("isAdult: false", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Paging_stops_at_the_page_limit()
    {
        var answers = new RecordedAnswers().Then(HttpStatusCode.OK, Page(true, 1));
        var client = new AniListClient(new HandlerFactory(answers), new ManualClock(Noon));

        var entries = await client.SeasonAsync(new AnimeSeason("WINTER", 2027), Ct);

        Assert.Equal(AniListClient.MaxPages, answers.Urls.Count);
        Assert.Equal(AniListClient.MaxPages, entries.Count);
    }

    [Fact]
    public async Task A_429_blocks_every_call_for_its_retry_after()
    {
        var answers = new RecordedAnswers()
            .Then(HttpStatusCode.TooManyRequests, """{"errors":[{"message":"Too Many Requests."}]}""", ("Retry-After", "30"))
            .Then(HttpStatusCode.OK, Page(false, 5));
        var clock = new ManualClock(Noon);
        var client = new AniListClient(new HandlerFactory(answers), clock);
        var season = new AnimeSeason("WINTER", 2027);

        await Assert.ThrowsAsync<AniListUnavailableException>(() => client.SeasonAsync(season, Ct));
        Assert.Equal(Noon.AddSeconds(30), client.BlockedUntil);

        clock.Now = Noon.AddSeconds(29);
        await Assert.ThrowsAsync<AniListUnavailableException>(() => client.SeasonAsync(season, Ct));
        Assert.Single(answers.Urls);

        clock.Now = Noon.AddSeconds(30);
        Assert.Equal([5], (await client.SeasonAsync(season, Ct)).Select(e => e.Id));
        Assert.Equal(2, answers.Urls.Count);
    }

    [Fact]
    public async Task An_exhausted_rate_limit_keeps_the_pages_read_and_waits_for_the_reset()
    {
        var reset = Noon.AddSeconds(45);
        var answers = new RecordedAnswers()
            .Then(HttpStatusCode.OK, Page(true, 1, 2), ("X-RateLimit-Limit", "90"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .Then(HttpStatusCode.OK, Page(false, 3), ("X-RateLimit-Remaining", "88"));
        var clock = new ManualClock(Noon);
        var client = new AniListClient(new HandlerFactory(answers), clock);
        var season = new AnimeSeason("WINTER", 2027);

        Assert.Equal([1, 2], (await client.SeasonAsync(season, Ct)).Select(e => e.Id));
        Assert.Single(answers.Urls);
        Assert.Equal(reset, client.BlockedUntil);

        await Assert.ThrowsAsync<AniListUnavailableException>(() => client.SeasonAsync(season, Ct));
        Assert.Single(answers.Urls);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "oops")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"errors":[{"message":"Validation"}],"data":null}""")]
    public async Task Errors_and_answers_without_data_are_unavailable(HttpStatusCode status, string body)
    {
        var client = new AniListClient(new HandlerFactory(new RecordedAnswers().Then(status, body)), new ManualClock(Noon));

        await Assert.ThrowsAsync<AniListUnavailableException>(() => client.SeasonAsync(new AnimeSeason("FALL", 2026), Ct));
    }
}
