using System.Net;
using System.Text;
using Snugshelf.Integrations.YouTube;

namespace Snugshelf.Integrations.Tests.YouTube;

/// <summary>HTTP shape of the YouTube and Google calls: conditional feed requests, the API key header, PKCE exchange, paging.</summary>
public sealed class YouTubeApiTests
{
    private const string Channel = YouTubeFeedParserTests.ChannelId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request, body));
            return answer(request, body);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Text(HttpStatusCode status, string body, string type = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, type) };

    [Fact]
    public async Task A_feed_request_sends_the_stored_validators_and_keeps_the_new_ones()
    {
        var handler = new StubHandler((_, _) =>
        {
            var response = Text(HttpStatusCode.OK, YouTubeFeedParserTests.Recorded, "application/atom+xml");
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v2\"");
            response.Content.Headers.LastModified = new DateTimeOffset(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
            return response;
        });
        var api = new YouTubeApi(new Factory(handler));

        var fetch = await api.FetchFeedAsync(Channel, "\"v1\"", "Thu, 10 Dec 2026 08:00:00 GMT", Ct);

        var request = Assert.Single(handler.Requests).Request;
        Assert.Equal($"https://www.youtube.com/feeds/videos.xml?channel_id={Channel}", request.RequestUri!.ToString());
        Assert.Equal("\"v1\"", Assert.Single(request.Headers.IfNoneMatch).ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero), request.Headers.IfModifiedSince);
        Assert.Equal((YouTubeFeedStatus.Ok, "\"v2\"", "Fri, 11 Dec 2026 08:00:00 GMT", 2), (fetch.Status, fetch.ETag, fetch.LastModified, fetch.Feed!.Entries.Count));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotModified, "", YouTubeFeedStatus.NotModified)]
    [InlineData(HttpStatusCode.NotFound, "", YouTubeFeedStatus.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError, "", YouTubeFeedStatus.Unreachable)]
    [InlineData(HttpStatusCode.OK, "<html>consent</html>", YouTubeFeedStatus.Malformed)]
    public async Task Feed_answers_map_to_their_status(HttpStatusCode status, string body, YouTubeFeedStatus expected)
    {
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => Text(status, body, "text/xml"))));

        var fetch = await api.FetchFeedAsync(Channel, null, null, Ct);

        Assert.Equal((expected, null), (fetch.Status, fetch.Feed));
    }

    [Fact]
    public async Task A_feed_of_another_channel_is_malformed()
    {
        var other = YouTubeFeedParserTests.Recorded.Replace("<yt:channelId>abcdefghijklmnopqrstuv</yt:channelId>",
            "<yt:channelId>UCzzzzzzzzzzzzzzzzzzzzzz</yt:channelId>", StringComparison.Ordinal);
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => Text(HttpStatusCode.OK, other, "text/xml"))));

        Assert.Equal(YouTubeFeedStatus.Malformed, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
    }

    [Fact]
    public async Task A_network_failure_is_unreachable()
    {
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => throw new HttpRequestException("reset"))));

        Assert.Equal(YouTubeFeedStatus.Unreachable, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
    }

    [Fact]
    public async Task A_handle_lookup_sends_the_key_as_header_never_in_the_query()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK,
            $$$"""{"kind":"youtube#channelListResponse","items":[{"kind":"youtube#channel","id":"{{{Channel}}}","snippet":{"title":"Werkstatt Kanal"}}]}"""));
        var api = new YouTubeApi(new Factory(handler));

        var result = await api.ChannelForHandleAsync("@Werkstatt", "test-key-value", Ct);

        var request = Assert.Single(handler.Requests).Request;
        Assert.Equal("https://www.googleapis.com/youtube/v3/channels?part=snippet&forHandle=%40Werkstatt", request.RequestUri!.ToString());
        Assert.DoesNotContain("test-key-value", request.RequestUri.ToString(), StringComparison.Ordinal);
        Assert.Equal(["test-key-value"], request.Headers.GetValues(YouTubeApi.ApiKeyHeader));
        Assert.Equal(new YouTubeChannelInfo(Channel, "Werkstatt Kanal"), result.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"items":[]}""", YouTubeErrors.ChannelNotFound)]
    [InlineData(HttpStatusCode.OK, """{"pageInfo":{"totalResults":0}}""", YouTubeErrors.ChannelNotFound)]
    [InlineData(HttpStatusCode.Forbidden, """{"error":{"code":403}}""", YouTubeErrors.ApiKeyRejected)]
    [InlineData(HttpStatusCode.BadRequest, """{"error":{"code":400}}""", YouTubeErrors.ApiKeyRejected)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", YouTubeErrors.Unreachable)]
    [InlineData(HttpStatusCode.OK, "not json", YouTubeErrors.Unreachable)]
    public async Task Handle_lookup_failures_have_their_code(HttpStatusCode status, string body, string code)
    {
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => Text(status, body))));

        Assert.Equal(code, (await api.ChannelForHandleAsync("@nobody", "k", Ct)).Code);
    }

    [Fact]
    public async Task The_code_exchange_posts_the_pkce_verifier_and_returns_the_token()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK, """{"access_token":"tok-1","expires_in":3599,"token_type":"Bearer"}"""));
        var api = new YouTubeApi(new Factory(handler));

        var token = await api.ExchangeCodeAsync("c0de", "client-1", "secret-1", "https://media.example/api/v1/youtube/oauth/callback", "verif", Ct);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "https://oauth2.googleapis.com/token"), (request.Method, request.RequestUri!.ToString()));
        Assert.Equal(
            "code=c0de&client_id=client-1&client_secret=secret-1&redirect_uri=https%3A%2F%2Fmedia.example%2Fapi%2Fv1%2Fyoutube%2Foauth%2Fcallback"
            + "&grant_type=authorization_code&code_verifier=verif", body);
        Assert.Equal("tok-1", token);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")]
    [InlineData(HttpStatusCode.OK, """{"token_type":"Bearer"}""")]
    [InlineData(HttpStatusCode.OK, """{"access_token":""}""")]
    public async Task A_failed_exchange_gives_no_token(HttpStatusCode status, string body)
    {
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => Text(status, body))));

        Assert.Null(await api.ExchangeCodeAsync("c", "i", "s", "https://x.example/cb", "v", Ct));
    }

    [Fact]
    public async Task Subscriptions_follow_the_page_token_with_the_bearer_token_and_drop_duplicates()
    {
        var handler = new StubHandler((request, _) => request.RequestUri!.Query.Contains("pageToken=P2", StringComparison.Ordinal)
            ? Text(HttpStatusCode.OK, """
                {"items":[
                  {"snippet":{"title":"Zwei","resourceId":{"kind":"youtube#channel","channelId":"UCbbbbbbbbbbbbbbbbbbbbbb"}}},
                  {"snippet":{"title":"Eins doppelt","resourceId":{"kind":"youtube#channel","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"}}}]}
                """)
            : Text(HttpStatusCode.OK, """
                {"nextPageToken":"P2","items":[
                  {"snippet":{"title":"Eins","resourceId":{"kind":"youtube#channel","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"}}},
                  {"snippet":{"title":"Kaputt","resourceId":{"kind":"youtube#channel","channelId":"nope"}}}]}
                """));
        var api = new YouTubeApi(new Factory(handler));

        var list = await api.SubscriptionsAsync("tok-1", Ct);

        Assert.Equal([new YouTubeChannelInfo("UCaaaaaaaaaaaaaaaaaaaaaa", "Eins"), new YouTubeChannelInfo("UCbbbbbbbbbbbbbbbbbbbbbb", "Zwei")], list);
        Assert.Equal(
        [
            "https://www.googleapis.com/youtube/v3/subscriptions?part=snippet&mine=true&maxResults=50",
            "https://www.googleapis.com/youtube/v3/subscriptions?part=snippet&mine=true&maxResults=50&pageToken=P2",
        ], handler.Requests.Select(r => r.Request.RequestUri!.ToString()));
        Assert.All(handler.Requests, r => Assert.Equal("Bearer tok-1", r.Request.Headers.Authorization!.ToString()));
    }

    [Fact]
    public async Task A_failed_subscription_page_fails_the_list()
    {
        var api = new YouTubeApi(new Factory(new StubHandler((_, _) => Text(HttpStatusCode.Unauthorized, "{}"))));

        Assert.Null(await api.SubscriptionsAsync("tok", Ct));
    }
}
