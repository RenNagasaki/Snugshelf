using System.Net;
using Microsoft.Extensions.Time.Testing;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>
/// HTTP shape of the YouTube and Google calls (D164): conditional feed requests, PKCE exchange, refresh and revoke, bearer
/// only Data API reads with paging and filtering, and the quota gate.
/// </summary>
public sealed class YouTubeApiTests
{
    private const string Channel = YouTubeFeedParserTests.ChannelId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset Noon = new(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);

    private static YouTubeApi Api(HttpMessageHandler handler, TimeProvider? time = null) =>
        new(new FakeHttpClients(handler), new YouTubeQuota(time ?? new FakeTimeProvider(Noon)));

    private static HttpResponseMessage Text(HttpStatusCode status, string body, string type = "application/json") =>
        StubHandler.Text(status, body, type);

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
        var api = Api(handler);

        var fetch = await api.FetchFeedAsync(Channel, "\"v1\"", "Thu, 10 Dec 2026 08:00:00 GMT", Ct);

        var request = Assert.Single(handler.Requests).Request;
        Assert.Equal($"https://www.youtube.com/feeds/videos.xml?channel_id={Channel}", request.RequestUri!.ToString());
        Assert.Equal("\"v1\"", Assert.Single(request.Headers.IfNoneMatch).ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero), request.Headers.IfModifiedSince);
        Assert.Equal((YouTubeFeedStatus.Ok, "\"v2\"", "Fri, 11 Dec 2026 08:00:00 GMT", 2), (fetch.Status, fetch.ETag, fetch.LastModified, fetch.Feed!.Entries.Count));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotModified, "", nameof(YouTubeFeedStatus.NotModified))]
    [InlineData(HttpStatusCode.NotFound, "", nameof(YouTubeFeedStatus.NotFound))]
    [InlineData(HttpStatusCode.InternalServerError, "", nameof(YouTubeFeedStatus.Unreachable))]
    [InlineData(HttpStatusCode.OK, "<html>consent</html>", nameof(YouTubeFeedStatus.Malformed))]
    public async Task Feed_answers_map_to_their_status(HttpStatusCode status, string body, string expected)
    {
        var api = Api(new StubHandler((_, _) => Text(status, body, "text/xml")));

        var fetch = await api.FetchFeedAsync(Channel, null, null, Ct);

        Assert.Equal((expected, null), (fetch.Status.ToString(), fetch.Feed));
    }

    [Fact]
    public async Task A_feed_of_another_channel_is_malformed()
    {
        var other = YouTubeFeedParserTests.Recorded.Replace("<yt:channelId>abcdefghijklmnopqrstuv</yt:channelId>",
            "<yt:channelId>UCzzzzzzzzzzzzzzzzzzzzzz</yt:channelId>", StringComparison.Ordinal);
        var api = Api(new StubHandler((_, _) => Text(HttpStatusCode.OK, other, "text/xml")));

        Assert.Equal(YouTubeFeedStatus.Malformed, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
    }

    [Fact]
    public async Task A_network_failure_is_unreachable()
    {
        var api = Api(new StubHandler((_, _) => throw new HttpRequestException("reset")));

        Assert.Equal(YouTubeFeedStatus.Unreachable, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
    }

    [Fact]
    public async Task Every_call_takes_a_client_of_the_host_with_30_seconds_and_a_body_limit()
    {
        var clients = new FakeHttpClients(new StubHandler((_, _) => Text(HttpStatusCode.OK, "{}")));
        var api = new YouTubeApi(clients, new YouTubeQuota(new FakeTimeProvider(Noon)));

        await api.FetchFeedAsync(Channel, null, null, Ct);
        await api.RefreshAsync("1//rt", "i", "s", Ct);
        await api.RevokeAsync("1//rt", Ct);
        await api.OwnChannelAsync("ya29.t", Ct);

        Assert.Equal(["youtube", "youtube", "youtube", "youtube"], clients.Created.Select(c => c.Name));
        Assert.All(clients.Created, c => Assert.Equal((TimeSpan.FromSeconds(30), 4L * 1024 * 1024), (c.Client.Timeout, c.Client.MaxResponseContentBufferSize)));
    }

    [Fact]
    public async Task An_answer_over_the_body_limit_is_a_malformed_feed_and_a_failed_call()
    {
        var api = Api(new StubHandler((_, _) => Text(HttpStatusCode.OK, new string(' ', YouTubeApi.MaxAnswerBytes + 1))));

        Assert.Equal(YouTubeFeedStatus.Malformed, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
        Assert.Equal(YouTubeCallStatus.Failed, (await api.OwnChannelAsync("ya29.t", Ct)).Status);
    }

    [Fact]
    public async Task A_body_that_stalls_after_the_headers_ends_with_the_token_of_the_caller()
    {
        var body = new StallingContent();
        var api = Api(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = body }));
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var fetch = api.FetchFeedAsync(Channel, null, null, budget.Token);
        await body.Reading.WaitAsync(Ct);
        await budget.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
    }

    [Fact]
    public async Task A_connection_lost_in_the_body_is_unreachable_and_a_failed_call()
    {
        var api = Api(new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new BrokenContent() }));

        Assert.Equal(YouTubeFeedStatus.Unreachable, (await api.FetchFeedAsync(Channel, null, null, Ct)).Status);
        Assert.Equal(YouTubeCallStatus.Failed, (await api.SubscriptionsAsync("ya29.t", Ct)).Status);
    }

    [Fact]
    public async Task The_code_exchange_posts_the_pkce_verifier_and_returns_both_tokens()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK, """{"access_token":"ya29.tok-1","expires_in":3599,"refresh_token":"1//rt-1","token_type":"Bearer"}"""));
        var api = Api(handler);

        var answer = await api.ExchangeCodeAsync("c0de", "client-1", "secret-1", "https://media.example/api/v1/youtube/oauth/callback", "verif", Ct);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "https://oauth2.googleapis.com/token"), (request.Method, request.RequestUri!.ToString()));
        Assert.Equal(
            "code=c0de&client_id=client-1&client_secret=secret-1&redirect_uri=https%3A%2F%2Fmedia.example%2Fapi%2Fv1%2Fyoutube%2Foauth%2Fcallback"
            + "&grant_type=authorization_code&code_verifier=verif", body);
        Assert.Equal((YouTubeTokenStatus.Ok, new YouTubeTokens("ya29.tok-1", 3599, "1//rt-1")), (answer.Status, answer.Tokens));
    }

    [Fact]
    public async Task A_refresh_posts_the_refresh_grant()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK, """{"access_token":"ya29.tok-2","expires_in":1800}"""));

        var answer = await Api(handler).RefreshAsync("1//rt-1", "client-1", "secret-1", Ct);

        Assert.Equal("refresh_token=1%2F%2Frt-1&client_id=client-1&client_secret=secret-1&grant_type=refresh_token", Assert.Single(handler.Requests).Body);
        Assert.Equal(new YouTubeTokens("ya29.tok-2", 1800, null), answer.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""", nameof(YouTubeTokenStatus.InvalidGrant))]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""", nameof(YouTubeTokenStatus.InvalidClient))]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"unauthorized_client"}""", nameof(YouTubeTokenStatus.UnauthorizedClient))]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_request"}""", nameof(YouTubeTokenStatus.Failed))]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", nameof(YouTubeTokenStatus.Failed))]
    [InlineData(HttpStatusCode.OK, """{"token_type":"Bearer"}""", nameof(YouTubeTokenStatus.Failed))]
    public async Task Token_errors_are_told_apart(HttpStatusCode status, string body, string expected)
    {
        var answer = await Api(new StubHandler((_, _) => Text(status, body))).RefreshAsync("1//rt", "i", "s", Ct);

        Assert.Equal((expected, null), (answer.Status.ToString(), answer.Tokens));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task Revoke_posts_the_token_as_form(HttpStatusCode status, bool expected)
    {
        var handler = new StubHandler((_, _) => Text(status, "{}"));

        var revoked = await Api(handler).RevokeAsync("1//rt-1", Ct);

        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal((HttpMethod.Post, "https://oauth2.googleapis.com/revoke", "token=1%2F%2Frt-1", expected),
            (request.Method, request.RequestUri!.ToString(), body, revoked));
        Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Subscriptions_follow_the_page_token_with_the_bearer_token_only_and_drop_duplicates_and_foreign_images()
    {
        var handler = new StubHandler((request, _) => request.RequestUri!.Query.Contains("pageToken=P2", StringComparison.Ordinal)
            ? Text(HttpStatusCode.OK, """
                {"items":[
                  {"snippet":{"title":"Zwei","publishedAt":"2026-01-02T10:00:00Z","resourceId":{"kind":"youtube#channel","channelId":"UCbbbbbbbbbbbbbbbbbbbbbb"},
                    "thumbnails":{"default":{"url":"https://evil.example/b.jpg"}}}},
                  {"snippet":{"title":"Eins doppelt","resourceId":{"kind":"youtube#channel","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"}}}]}
                """)
            : Text(HttpStatusCode.OK, """
                {"nextPageToken":"P2","items":[
                  {"snippet":{"title":"Eins","publishedAt":"2025-05-01T08:30:00Z","resourceId":{"kind":"youtube#channel","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa"},
                    "thumbnails":{"default":{"url":"https://yt3.ggpht.com/a=s88"},"high":{"url":"https://yt3.ggpht.com/a=s800"}}}},
                  {"snippet":{"title":"Kaputt","resourceId":{"kind":"youtube#channel","channelId":"nope"}}}]}
                """));

        var list = await Api(handler).SubscriptionsAsync("ya29.tok-1", Ct);

        Assert.Equal(YouTubeCallStatus.Ok, list.Status);
        Assert.True(list.Value!.Complete);
        Assert.Equal(
        [
            new YouTubeSubscription("UCaaaaaaaaaaaaaaaaaaaaaa", "Eins", "https://yt3.ggpht.com/a=s800", new DateTimeOffset(2025, 5, 1, 8, 30, 0, TimeSpan.Zero)),
            new YouTubeSubscription("UCbbbbbbbbbbbbbbbbbbbbbb", "Zwei", null, new DateTimeOffset(2026, 1, 2, 10, 0, 0, TimeSpan.Zero)),
        ], list.Value.Items);
        Assert.Equal(
        [
            "https://www.googleapis.com/youtube/v3/subscriptions?part=snippet&mine=true&maxResults=50",
            "https://www.googleapis.com/youtube/v3/subscriptions?part=snippet&mine=true&maxResults=50&pageToken=P2",
        ], handler.Requests.Select(r => r.Request.RequestUri!.ToString()));
        Assert.All(handler.Requests, r => Assert.Equal("Bearer ya29.tok-1", r.Request.Headers.Authorization!.ToString()));
        Assert.All(handler.Requests, r => Assert.DoesNotContain("key=", r.Request.RequestUri!.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Subscriptions_stop_at_the_page_cap_and_say_so()
    {
        var page = 0;
        var handler = new StubHandler((_, _) =>
        {
            page++;
            return Text(HttpStatusCode.OK, "{\"nextPageToken\":\"P" + page + "\",\"items\":[{\"snippet\":{\"title\":\"C\",\"resourceId\":{\"channelId\":\"UC"
                + page.ToString("D22", System.Globalization.CultureInfo.InvariantCulture) + "\"}}}]}");
        });

        var list = await Api(handler).SubscriptionsAsync("ya29.t", Ct);

        Assert.Equal((YouTubeApi.MaxSubscriptionPages, YouTubeApi.MaxSubscriptionPages, false),
            (handler.Requests.Count, list.Value!.Items.Count, list.Value.Complete));
    }

    [Fact]
    public async Task Playlist_items_skip_private_and_deleted_entries_and_keep_the_order()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK, """
            {"nextPageToken":"N2","items":[
              {"snippet":{"title":"Eins","position":0,"videoOwnerChannelId":"UCaaaaaaaaaaaaaaaaaaaaaa","videoOwnerChannelTitle":"Werkstatt"},
               "contentDetails":{"videoId":"AAAAAAAAAA1","videoPublishedAt":"2026-12-01T10:00:00Z"},"status":{"privacyStatus":"public"}},
              {"snippet":{"title":"Private video","position":1},"contentDetails":{"videoId":"AAAAAAAAAA2","videoPublishedAt":"2026-12-02T10:00:00Z"},
               "status":{"privacyStatus":"private"}},
              {"snippet":{"title":"Deleted video","position":2},"contentDetails":{"videoId":"AAAAAAAAAA3"},"status":{"privacyStatus":"public"}},
              {"snippet":{"title":"Zwei","position":3},"contentDetails":{"videoId":"AAAAAAAAAA4","videoPublishedAt":"2026-12-03T10:00:00Z"},
               "status":{"privacyStatus":"unlisted"}}]}
            """));

        var page = await Api(handler).PlaylistItemsAsync("ya29.t", "PLx1", "N1", Ct);

        Assert.Equal("https://www.googleapis.com/youtube/v3/playlistItems?part=snippet,contentDetails,status&playlistId=PLx1&maxResults=50&pageToken=N1",
            Assert.Single(handler.Requests).Request.RequestUri!.ToString());
        Assert.Equal(["AAAAAAAAAA1", "AAAAAAAAAA4"], page.Value!.Entries.Select(e => e.VideoId));
        Assert.Equal(("UCaaaaaaaaaaaaaaaaaaaaaa", "Werkstatt", "N2"), (page.Value.Entries[0].ChannelId, page.Value.Entries[0].ChannelTitle, page.Value.NextPageToken));
    }

    [Fact]
    public async Task Videos_go_in_batches_of_50_and_unknown_ids_are_missing()
    {
        var ids = Enumerable.Range(0, 51).Select(i => $"V{i:D10}").ToList();
        var handler = new StubHandler((request, _) => request.RequestUri!.Query.Contains("V0000000050", StringComparison.Ordinal)
            ? Text(HttpStatusCode.OK, """{"items":[]}""")
            : Text(HttpStatusCode.OK, """
                {"items":[{"id":"V0000000001","snippet":{"title":"T","channelId":"UCaaaaaaaaaaaaaaaaaaaaaa","channelTitle":"Werkstatt",
                  "publishedAt":"2026-12-01T10:00:00Z"},"contentDetails":{"duration":"PT1H2M3S"}}]}
                """));

        var videos = await Api(handler).VideosAsync("ya29.t", ids, Ct);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(new YouTubeVideoInfo("V0000000001", "T", "UCaaaaaaaaaaaaaaaaaaaaaa", "Werkstatt", new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), 3723),
            Assert.Single(videos.Value!).Value);
    }

    [Fact]
    public async Task Quota_exceeded_closes_the_gate_until_midnight_pacific_and_sends_nothing_meanwhile()
    {
        var time = new FakeTimeProvider(Noon);
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.Forbidden,
            """{"error":{"code":403,"message":"quota","errors":[{"message":"quota","domain":"youtube.quota","reason":"quotaExceeded"}]}}"""));
        var api = Api(handler, time);

        var first = await api.VideosAsync("ya29.t", ["AAAAAAAAAA1"], Ct);
        time.SetUtcNow(new DateTimeOffset(2026, 12, 17, 7, 59, 0, TimeSpan.Zero));
        var blocked = await api.SubscriptionsAsync("ya29.t", Ct);
        time.SetUtcNow(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        var after = await api.SubscriptionsAsync("ya29.t", Ct);

        Assert.Equal((YouTubeCallStatus.QuotaExceeded, YouTubeCallStatus.QuotaExceeded, YouTubeCallStatus.QuotaExceeded), (first.Status, blocked.Status, after.Status));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData("2026-12-16T20:00:00Z", "2026-12-17T08:00:00Z")]
    [InlineData("2026-07-01T06:59:00Z", "2026-07-01T07:00:00Z")]
    [InlineData("2026-03-08T09:00:00Z", "2026-03-09T07:00:00Z")]
    public void The_reset_is_the_next_midnight_in_los_angeles(string now, string reset)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        Assert.Equal(DateTimeOffset.Parse(reset, culture), YouTubeQuota.NextReset(DateTimeOffset.Parse(now, culture)));
    }

    [Fact]
    public async Task A_rate_limit_is_retried_once()
    {
        var calls = 0;
        var handler = new StubHandler((_, _) => ++calls == 1
            ? Text(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"rateLimitExceeded"}]}}""")
            : Text(HttpStatusCode.OK, """{"items":[{"id":"UCaaaaaaaaaaaaaaaaaaaaaa","snippet":{"title":"Ich"}}]}"""));

        var own = await Api(handler).OwnChannelAsync("ya29.t", Ct);

        Assert.Equal((2, new YouTubeOwnChannel("UCaaaaaaaaaaaaaaaaaaaaaa", "Ich")), (calls, own.Value));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, """{"items":[]}""", nameof(YouTubeCallStatus.Ok))]
    [InlineData(HttpStatusCode.Unauthorized, "{}", nameof(YouTubeCallStatus.Unauthorized))]
    [InlineData(HttpStatusCode.InternalServerError, "", nameof(YouTubeCallStatus.Failed))]
    public async Task An_account_without_a_channel_or_a_failure_has_no_own_channel(HttpStatusCode status, string body, string expected)
    {
        var own = await Api(new StubHandler((_, _) => Text(status, body))).OwnChannelAsync("ya29.t", Ct);

        Assert.Equal((expected, null), (own.Status.ToString(), own.Value));
    }

    [Fact]
    public async Task Uploads_playlists_come_from_content_details()
    {
        var handler = new StubHandler((_, _) => Text(HttpStatusCode.OK,
            """{"items":[{"id":"UCaaaaaaaaaaaaaaaaaaaaaa","contentDetails":{"relatedPlaylists":{"uploads":"UUaaaaaaaaaaaaaaaaaaaaaa"}}}]}"""));

        var uploads = await Api(handler).UploadsPlaylistsAsync("ya29.t", ["UCaaaaaaaaaaaaaaaaaaaaaa", "UCbbbbbbbbbbbbbbbbbbbbbb"], Ct);

        Assert.Equal("https://www.googleapis.com/youtube/v3/channels?part=contentDetails&id=UCaaaaaaaaaaaaaaaaaaaaaa,UCbbbbbbbbbbbbbbbbbbbbbb&maxResults=50",
            Assert.Single(handler.Requests).Request.RequestUri!.ToString());
        Assert.Equal(new Dictionary<string, string> { ["UCaaaaaaaaaaaaaaaaaaaaaa"] = "UUaaaaaaaaaaaaaaaaaaaaaa" }, uploads.Value);
    }

    private sealed class StallingContent : HttpContent
    {
        private readonly TaskCompletionSource _reading = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Reading => _reading.Task;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new NotSupportedException("The client reads with a token.");

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            _reading.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class BrokenContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new IOException("reset");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
