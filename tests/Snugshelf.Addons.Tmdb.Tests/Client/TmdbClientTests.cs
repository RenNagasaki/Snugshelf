using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>The transport: key, retries, limits, unexpected bodies, and that nothing the addon says carries the key.</summary>
public sealed class TmdbClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ProviderUnavailableException> FailsAsync(TmdbFixture tmdb) =>
        Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Client.GetAsync(false, "1", "en-US", "US", Ct));

    [Fact]
    public async Task Every_request_goes_to_tmdb_through_the_named_client()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/1", """{"id":1,"title":"Ok"}""");

        Assert.Equal("Ok", (await tmdb.Client.GetAsync(false, "1", "en-US", "US", Ct))!.Title);

        Assert.Equal(["tmdb"], tmdb.Http.Names);
        var request = Assert.Single(tmdb.Handler.Requests);
        Assert.Equal(
            "https://api.themoviedb.org/3/movie/1?language=en-US&append_to_response=credits,release_dates,external_ids,keywords&api_key=v3key",
            request.RequestUri!.AbsoluteUri);
        Assert.Equal(("Snugshelf", "application/json"), (request.Headers.UserAgent.ToString(), request.Headers.Accept.ToString()));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("  \n", false)]
    [InlineData("v3key", true)]
    public void The_key_decides_whether_tmdb_is_configured(string key, bool configured) =>
        Assert.Equal(configured, new TmdbFixture(key).Client.IsConfigured);

    [Fact]
    public async Task Without_a_key_nothing_is_asked()
    {
        var tmdb = new TmdbFixture("");

        Assert.Equal("TMDB is not configured.", (await FailsAsync(tmdb)).Message);
        Assert.Empty(tmdb.Handler.Requests);
    }

    [Fact]
    public async Task Busy_or_failing_server_is_retried_with_a_doubled_wait()
    {
        var tmdb = new TmdbFixture(retryDelay: TimeSpan.FromSeconds(1));
        tmdb.Handler.On("/3/movie/1", "", HttpStatusCode.TooManyRequests).On("/3/movie/1", "", HttpStatusCode.BadGateway).On("/3/movie/1", """{"id":1,"title":"Ok"}""");

        var result = await tmdb.Client.GetAsync(false, "1", "en-US", "US", Ct);

        Assert.Equal("Ok", result!.Title);
        Assert.Equal(3, tmdb.Handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], tmdb.Clock.Waits);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(60, 10)]
    [InlineData(0, 1)]
    public async Task Retry_after_replaces_the_wait_up_to_10_seconds(int retryAfter, int waited)
    {
        var tmdb = new TmdbFixture(retryDelay: TimeSpan.FromSeconds(1), fireAtOnce: TimeSpan.FromSeconds(10));
        tmdb.Handler.On("/3/movie/1", () => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter)) },
        }).On("/3/movie/1", """{"id":1,"title":"Ok"}""");

        await tmdb.Client.GetAsync(false, "1", "en-US", "US", Ct);

        Assert.Equal([TimeSpan.FromSeconds(waited)], tmdb.Clock.Waits);
    }

    [Fact]
    public async Task Unavailable_after_three_tries()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/1", "", HttpStatusCode.ServiceUnavailable);

        Assert.Equal("TMDB answered 503.", (await FailsAsync(tmdb)).Message);
        Assert.Equal(3, tmdb.Handler.Requests.Count);
    }

    [Fact]
    public async Task A_wrong_key_is_not_retried_and_404_is_null()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/1", "", HttpStatusCode.Unauthorized);

        Assert.Equal("TMDB answered 401.", (await FailsAsync(tmdb)).Message);
        Assert.Single(tmdb.Handler.Requests);
        Assert.Null(await tmdb.Client.GetAsync(false, "2", "en-US", "US", Ct));
    }

    [Fact]
    public async Task A_try_without_an_answer_ends_after_its_limit_and_the_third_one_is_an_outage()
    {
        var silent = new SilentHandler();
        var tmdb = new TmdbFixture(handler: silent);

        var call = tmdb.Client.GetAsync(false, "1", "en-US", "US", Ct);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await silent.NextRequestAsync(Ct);
            Assert.False(call.IsCompleted);
            tmdb.Clock.Advance(TmdbClient.TryLimit);
        }

        Assert.Equal("TMDB did not answer in time.", (await Assert.ThrowsAsync<ProviderUnavailableException>(() => call)).Message);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation_and_is_not_retried()
    {
        var silent = new SilentHandler();
        var tmdb = new TmdbFixture(handler: silent);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var call = tmdb.Client.GetAsync(false, "1", "en-US", "US", caller.Token);
        await silent.NextRequestAsync(Ct);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(["tmdb"], tmdb.Http.Names);
    }

    [Theory]
    [InlineData("<html><body>Sign in</body></html>")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("\"text\"")]
    [InlineData("""{"id":1,"title":""")]
    [InlineData("""{"title":"A","title":"B"}""")]
    [InlineData("""{"title":"A","genres":"Action"}""")]
    [InlineData("""{"title":"A","keywords":[]}""")]
    public async Task A_body_that_is_not_the_expected_json_is_an_outage_without_a_retry(string body)
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/1", body);

        var failure = await FailsAsync(tmdb);

        Assert.Equal("TMDB answered with something other than the expected JSON.", failure.Message);
        Assert.Single(tmdb.Handler.Requests);
    }

    [Fact]
    public async Task A_list_with_results_of_a_wrong_type_is_an_outage_not_an_empty_page()
    {
        var tmdb = new TmdbFixture();
        tmdb.Handler.On("/3/movie/popular", """{"page":1,"total_pages":3,"results":{"id":1}}""");

        await Assert.ThrowsAsync<ProviderUnavailableException>(() => tmdb.Client.DiscoverAsync(
            DiscoverCategory.Movies, DiscoverList.Popular, CatalogueContentKinds.Movie, 1, "en-US", "US", "UTC", Ct));
    }

    [Theory]
    [InlineData("0123456789abcdef-secret")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.secret")]
    public async Task No_exception_and_no_log_line_carries_the_key_or_an_address(string key)
    {
        using var logs = new RecordingLogs();
        var failures = new List<Exception>();
        foreach (var answer in new Func<HttpRequestMessage, HttpResponseMessage>[]
        {
            r => throw new HttpRequestException($"No connection to {r.RequestUri} with {r.Headers.Authorization}"),
            r => throw new IOException($"Broken pipe to {r.RequestUri} with {r.Headers.Authorization}"),
            r => throw new TaskCanceledException($"Gave up on {r.RequestUri} with {r.Headers.Authorization}"),
            r => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent($"{r.RequestUri}") },
            r => new HttpResponseMessage(HttpStatusCode.Unauthorized) { ReasonPhrase = $"{r.RequestUri}" },
            r => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = r.RequestUri } },
            r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{r.RequestUri}") },
        })
            failures.Add(await FailsAsync(new TmdbFixture(key, handler: new AnswerHandler(answer), logs: logs)));

        Assert.Equal(7, failures.Count);
        Assert.Equal(12, logs.Lines.Count(l => l.Level == LogLevel.Debug));
        Assert.Equal((LogLevel.Debug, "TMDB call failed, try 1 of 3: TMDB is not reachable."), logs.Lines[0]);
        Assert.All([.. failures.Select(f => f.ToString()), .. logs.Lines.Select(l => l.Text)], text =>
        {
            Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("api_key", text, StringComparison.Ordinal);
            Assert.DoesNotContain("://", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_read_token_with_a_line_break_fails_without_naming_it()
    {
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => new TmdbFixture("eyJhbGci\nsecret").Client.GetAsync(false, "1", "en-US", "US", Ct));

        Assert.DoesNotContain("secret", failure.ToString(), StringComparison.Ordinal);
    }

    private sealed class AnswerHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }
}
