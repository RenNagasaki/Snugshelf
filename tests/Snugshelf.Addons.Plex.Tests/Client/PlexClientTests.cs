using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexClientTests
{
    private const string Sections = "plex.example.org/library/sections";

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<JsonElement> GetSectionsAsync(PlexFixture plex, CancellationToken token) =>
        plex.Client.GetJsonAsync(PlexFixture.Server, PlexFixture.Token, "library/sections", token);

    private static async Task<ImportSourceUnavailableException> FailureAsync(Func<Task> call)
    {
        var failure = await Assert.ThrowsAsync<ImportSourceUnavailableException>(call);
        Assert.DoesNotContain(PlexFixture.Token, failure.ToString(), StringComparison.Ordinal);
        return failure;
    }

    [Fact]
    public async Task A_request_carries_the_token_only_as_a_header_and_goes_through_the_named_client()
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, """{"MediaContainer":{"size":2}}""");

        var container = await plex.Client.GetJsonAsync(new Uri("http://plex.example.org:32400"), PlexFixture.Token, "library/sections?a=1", Ct, 500, 250);

        Assert.Equal(2, PlexJson.Long(container, "size"));
        var request = Assert.Single(plex.Handler.Requests);
        Assert.Equal(("GET", "http://plex.example.org:32400/library/sections?a=1", null), (request.Method, request.Url, request.Body));
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["Accept"] = "application/json",
                ["X-Plex-Token"] = PlexFixture.Token,
                ["X-Plex-Product"] = "Snugshelf",
                ["X-Plex-Client-Identifier"] = "snugshelf-import",
                ["X-Plex-Container-Start"] = "500",
                ["X-Plex-Container-Size"] = "250",
            },
            request.Headers);
        var created = Assert.Single(plex.Http.Created);
        Assert.Equal(("plex", Timeout.InfiniteTimeSpan), (created.Name, created.Client.Timeout));
    }

    [Fact]
    public async Task A_call_without_a_token_sends_none_and_a_body_and_an_identifier_go_along()
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/api/v2/pins", "{}", HttpStatusCode.Created);

        var answer = await plex.Client.SendAsync(
            new PlexCall(HttpMethod.Post, PlexClient.PlexTv, "api/v2/pins?strong=true", null, ClientIdentifier: "snugshelf-1", JsonBody: """{"a":1}"""), Ct);

        Assert.Equal((HttpStatusCode.Created, "{}", true), (answer.Status, answer.Body, answer.IsSuccess));
        var request = Assert.Single(plex.Handler.Requests);
        Assert.Equal(("POST", "https://plex.tv/api/v2/pins?strong=true", """{"a":1}"""), (request.Method, request.Url, request.Body));
        Assert.Equal("snugshelf-1", request.Headers["X-Plex-Client-Identifier"]);
        Assert.DoesNotContain("X-Plex-Token", request.Headers.Keys);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ImportFailureReason.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, ImportFailureReason.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound, ImportFailureReason.BadResponse)]
    [InlineData(HttpStatusCode.InternalServerError, ImportFailureReason.BadResponse)]
    public async Task A_status_outside_2xx_has_its_reason(HttpStatusCode status, ImportFailureReason reason)
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, "echo " + PlexFixture.Token, status);

        Assert.Equal(reason, (await FailureAsync(() => GetSectionsAsync(plex, Ct))).Reason);
    }

    [Theory]
    [InlineData("<html>synthetic-owner-token-0001</html>")]
    [InlineData("""{"MediaContainer":synthetic-owner-token-0001}""")]
    [InlineData("""{"other":{}}""")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task An_answer_that_is_not_from_Plex_is_a_bad_response(string body)
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, body);

        Assert.Equal(ImportFailureReason.BadResponse, (await FailureAsync(() => GetSectionsAsync(plex, Ct))).Reason);
    }

    [Fact]
    public async Task An_unknown_charset_is_a_bad_response()
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, () =>
        {
            var content = new ByteArrayContent("{}"u8.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", "application/json; charset=nonsense");
            return new HttpResponseMessage { Content = content };
        });

        Assert.Equal(ImportFailureReason.BadResponse, (await FailureAsync(() => GetSectionsAsync(plex, Ct))).Reason);
    }

    [Fact]
    public async Task A_refused_connection_is_unreachable_even_when_the_error_repeats_the_token()
    {
        var plain = new PlexFixture(new FailingHandler(new HttpRequestException("Connection refused")));
        var echo = new PlexFixture(new FailingHandler(new HttpRequestException("header " + PlexFixture.Token)));

        var failure = await FailureAsync(() => GetSectionsAsync(plain, Ct));
        Assert.Equal((ImportFailureReason.Unreachable, "Connection refused"), (failure.Reason, failure.InnerException?.Message));
        failure = await FailureAsync(() => GetSectionsAsync(echo, Ct));
        Assert.Equal((ImportFailureReason.Unreachable, null), (failure.Reason, failure.InnerException));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cut_body_is_unreachable(bool http)
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, () => new BrokenBody(http ? new HttpRequestException("cut") : new IOException("cut")).Answer());

        Assert.Equal(ImportFailureReason.Unreachable, (await FailureAsync(() => GetSectionsAsync(plex, Ct))).Reason);
    }

    [Fact]
    public async Task A_silent_server_is_unreachable_after_100_seconds()
    {
        var plex = new PlexFixture(new SilentHandler());

        var call = GetSectionsAsync(plex, Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(100) - Tick);
        Assert.False(call.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.Equal(ImportFailureReason.Unreachable, (await FailureAsync(() => call)).Reason);
    }

    [Fact]
    public async Task A_stalled_body_is_unreachable_after_the_same_100_seconds()
    {
        var plex = new PlexFixture();
        var body = new BrokenBody(null);
        plex.Handler.On(Sections, () => body.Answer());

        var call = GetSectionsAsync(plex, Ct);
        await body.Waiting.WaitAsync(Ct);
        plex.Clock.Advance(TimeSpan.FromSeconds(100) - Tick);
        Assert.False(call.IsCompleted);
        plex.Clock.Advance(Tick);

        Assert.Equal(ImportFailureReason.Unreachable, (await FailureAsync(() => call)).Reason);
    }

    [Fact]
    public async Task A_refused_token_is_reported_without_waiting_for_a_stalled_body()
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, () => new BrokenBody(null).Answer(HttpStatusCode.Unauthorized));

        Assert.Equal(ImportFailureReason.Unauthorized, (await FailureAsync(() => GetSectionsAsync(plex, Ct))).Reason);
    }

    [Fact]
    public async Task A_token_that_fits_no_header_is_refused_without_a_request()
    {
        var plex = new PlexFixture();
        const string Broken = "synthetic-t\u00f6ken";

        var failure = await FailureAsync(() => plex.Client.GetJsonAsync(PlexFixture.Server, Broken, "library/sections", Ct));

        Assert.Equal(ImportFailureReason.Unauthorized, failure.Reason);
        Assert.DoesNotContain(Broken, failure.ToString(), StringComparison.Ordinal);
        Assert.Empty(plex.Handler.Requests);
    }

    [Fact]
    public async Task A_cancelled_caller_stays_a_cancellation()
    {
        var plex = new PlexFixture(new SilentHandler());
        using var caller = new CancellationTokenSource();

        var call = GetSectionsAsync(plex, caller.Token);
        var picture = plex.Client.TryGetBytesAsync(new Uri("https://plex.tv/avatar"), 10, caller.Token);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => picture);
    }

    /// <summary>The waits between three tries, all in seconds; 0 means no <c>Retry-After</c>.</summary>
    [Theory]
    [InlineData(2, 0, 2, 4)]
    [InlineData(2, 1, 1, 1)]
    [InlineData(2, 3, 2, 3)]
    [InlineData(2, 600, 2, 4)]
    [InlineData(40, 0, 40, 60)]
    public async Task Three_429_are_rate_limited_after_two_waits(int delay, int retryAfter, int first, int second)
    {
        var plex = new PlexFixture(retryDelay: TimeSpan.FromSeconds(delay), fireAtOnce: TimeSpan.FromSeconds(60));
        plex.Handler.On(Sections, () => TooMany(retryAfter));

        var failure = await FailureAsync(() => GetSectionsAsync(plex, Ct));

        Assert.Equal(ImportFailureReason.RateLimited, failure.Reason);
        Assert.Equal(3, plex.Handler.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(first), TimeSpan.FromSeconds(second)], plex.Clock.Waits);
    }

    [Fact]
    public async Task An_answer_after_a_429_is_used()
    {
        var plex = new PlexFixture(fireAtOnce: TimeSpan.FromSeconds(60));
        plex.Handler.On(Sections, () => TooMany(0)).On(Sections, """{"MediaContainer":{"size":3}}""");

        Assert.Equal(3, PlexJson.Long(await GetSectionsAsync(plex, Ct), "size"));
        Assert.Equal([TimeSpan.FromSeconds(2)], plex.Clock.Waits);
    }

    private static HttpResponseMessage TooMany(int retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter > 0)
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter));
        return response;
    }

    [Theory]
    [InlineData("""{"MediaContainer":{"Metadata":[{"n":3}]}}""", new[] { 1L, 2L, 3L })]
    [InlineData("""{"MediaContainer":{}}""", new[] { 1L, 2L })]
    public async Task Pages_are_read_until_a_short_one(string last, long[] expected)
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, """{"MediaContainer":{"Metadata":[{"n":1},{"n":2}]}}""").On(Sections, last);

        Assert.Equal(expected, await PagesAsync(plex));
        Assert.Equal([("0", "2"), ("2", "2")],
            plex.Handler.Requests.Select(r => (r.Headers["X-Plex-Container-Start"], r.Headers["X-Plex-Container-Size"])));
    }

    [Fact]
    public async Task A_full_page_at_the_total_size_is_the_last_one()
    {
        var plex = new PlexFixture();
        plex.Handler.On(Sections, """{"MediaContainer":{"totalSize":"2","Metadata":[{"n":1},{"n":2}]}}""");

        Assert.Equal([1L, 2L], await PagesAsync(plex));
        Assert.Single(plex.Handler.Requests);
    }

    private static async Task<List<long>> PagesAsync(PlexFixture plex)
    {
        var read = new List<long>();
        await foreach (var entry in plex.Client.GetPagedAsync(PlexFixture.Server, PlexFixture.Token, "library/sections", 2, Ct))
            read.Add(PlexJson.Long(entry, "n")!.Value);
        return read;
    }

    [Fact]
    public async Task Shared_servers_are_read_from_the_recorded_xml()
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/api/servers/m%201/shared_servers", PlexFixture.Answer("accounts", "shared-servers.xml"));

        var shared = await plex.Client.GetSharedServersAsync(PlexFixture.Token, "m 1", Ct);

        Assert.Equal(5, shared.Count);
        Assert.Equal(("synthetic-home-token-1001", null), shared["1001"]);
        Assert.Equal(("synthetic-friend-token-1002", "freundin@example.org"), shared["1002"]);
        var request = Assert.Single(plex.Handler.Requests);
        Assert.Equal(("application/xml", PlexFixture.Token), (request.Headers["Accept"], request.Headers["X-Plex-Token"]));
    }

    [Fact]
    public async Task Shared_servers_are_read_from_json_too_without_entries_that_lack_a_token()
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/api/servers/m1/shared_servers",
            """{"MediaContainer":{"SharedServer":[{"userID":1002,"accessToken":"t2","email":""},{"userID":1003},{"accessToken":"t4"}]}}""");

        Assert.Equal(new Dictionary<string, (string, string?)> { ["1002"] = ("t2", null) }, await plex.Client.GetSharedServersAsync(PlexFixture.Token, "m1", Ct));
    }

    [Theory]
    [InlineData("<MediaContainer><SharedServer accessToken=synthetic-owner-token-0001")]
    [InlineData("<synthetic-owner-token-0001></other>")]
    [InlineData("{\"other\":1}")]
    [InlineData("{synthetic-owner-token-0001")]
    [InlineData("")]
    public async Task An_unreadable_list_of_shared_servers_is_a_bad_response_that_quotes_nothing(string body)
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/api/servers/m1/shared_servers", body);

        var failure = await FailureAsync(() => plex.Client.GetSharedServersAsync("another-token", "m1", Ct));

        Assert.Equal((ImportFailureReason.BadResponse, null), (failure.Reason, failure.InnerException));
    }

    [Fact]
    public void Calls_answers_and_failures_print_neither_a_token_nor_a_pin_id()
    {
        var call = new PlexCall(HttpMethod.Get, PlexClient.PlexTv, "api/v2/pins/4711?x=1", PlexFixture.Token, JsonBody: "secret body");

        Assert.Equal("PlexCall { GET plex.tv/api/v2/pins/*** }", call.ToString());
        Assert.Equal("PlexAnswer { Status = 200 }", new PlexAnswer(HttpStatusCode.OK, "secret body").ToString());
        Assert.Equal("plex.tv answered 500 for /api/v2/pins/***.", PlexClient.Failure(call, HttpStatusCode.InternalServerError).Message);
        Assert.Equal("/library/metadata/1,2", PlexClient.PathOf("library/metadata/1,2?includeGuids=1"));
    }

    [Theory]
    [InlineData("https://plex.tv/small", 4, "png!")]
    [InlineData("https://plex.tv/small", 3, null)]
    [InlineData("https://plex.tv/unsized", 4, "png!")]
    [InlineData("https://plex.tv/unsized", 3, null)]
    [InlineData("https://plex.tv/missing", 4, null)]
    [InlineData("http://plex.tv/small", 4, null)]
    [InlineData("small", 4, null)]
    public async Task A_picture_needs_https_and_fits_the_limit(string url, int maxBytes, string? expected)
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/small", "png!").On("plex.tv/unsized", () => new HttpResponseMessage { Content = new StreamContent(WithoutLength("png!")) });

        var bytes = await plex.Client.TryGetBytesAsync(new Uri(url, UriKind.RelativeOrAbsolute), maxBytes, Ct);

        Assert.Equal(expected, bytes is null ? null : Encoding.ASCII.GetString(bytes));
    }

    private static CryptoStream WithoutLength(string text)
    {
        var encoded = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.ASCII.GetBytes(text)));
        return new CryptoStream(new MemoryStream(encoded), new FromBase64Transform(), CryptoStreamMode.Read);
    }

    [Fact]
    public async Task A_picture_that_breaks_off_or_cannot_be_loaded_is_no_picture()
    {
        var plex = new PlexFixture();
        plex.Handler.On("plex.tv/cut", () => new BrokenBody(new IOException("cut")).Answer());
        var refused = new PlexFixture(new FailingHandler(new HttpRequestException("refused")));

        Assert.Null(await plex.Client.TryGetBytesAsync(new Uri("https://plex.tv/cut"), 1024, Ct));
        Assert.Null(await refused.Client.TryGetBytesAsync(new Uri("https://plex.tv/cut"), 1024, Ct));
    }
}
