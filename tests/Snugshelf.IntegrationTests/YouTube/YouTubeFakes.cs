using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.YouTube;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Api;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Recorded-shape answers of YouTube and Google (values invented): channel feeds per channel id with status, body and
/// <c>ETag</c>; Data API <c>channels?forHandle=</c>; the OAuth token endpoint; <c>subscriptions?mine=true</c>. Every
/// request is logged with method, URL, headers and body. Unknown URLs answer 404.
/// </summary>
internal sealed class FakeYouTube : HttpMessageHandler
{
    public sealed record Call(HttpMethod Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body);

    public sealed record FeedAnswer(HttpStatusCode Status, string Body = "", string? ETag = null);

    private readonly ConcurrentQueue<Call> _calls = new();

    public ConcurrentDictionary<string, FeedAnswer> Feeds { get; } = new(StringComparer.Ordinal);

    /// <summary>Handle (with <c>@</c>) to channel id and title.</summary>
    public ConcurrentDictionary<string, (string ChannelId, string Title)> Handles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string AccessToken { get; set; } = "fake-access-token-31337";

    public IReadOnlyList<(string ChannelId, string Title)> Subscriptions { get; set; } = [];

    public IReadOnlyList<Call> Calls => [.. _calls];

    public IReadOnlyList<Call> FeedCalls => [.. _calls.Where(c => c.Url.StartsWith(YouTubeApi.FeedUrl, StringComparison.Ordinal))];

    public static string FeedXml(string title, params (string VideoId, string Title, DateTimeOffset Published)[] entries)
    {
        var body = new StringBuilder();
        body.Append("""<?xml version="1.0" encoding="UTF-8"?><feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns:media="http://search.yahoo.com/mrss/" xmlns="http://www.w3.org/2005/Atom">""");
        body.Append("<title>").Append(System.Security.SecurityElement.Escape(title)).Append("</title>");
        foreach (var (id, name, published) in entries)
        {
            body.Append("<entry><id>yt:video:").Append(id).Append("</id><yt:videoId>").Append(id).Append("</yt:videoId><title>")
                .Append(System.Security.SecurityElement.Escape(name)).Append("</title><published>")
                .Append(published.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture))
                .Append("</published><media:group><media:thumbnail url=\"https://i2.ytimg.com/vi/").Append(id).Append("/hqdefault.jpg\"/></media:group></entry>");
        }
        return body.Append("</feed>").ToString();
    }

    public void Feed(string channelId, string title, string? etag, params (string VideoId, string Title, DateTimeOffset Published)[] entries) =>
        Feeds[channelId] = new FeedAnswer(HttpStatusCode.OK, FeedXml(title, entries), etag);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        _calls.Enqueue(new Call(request.Method, url, headers, body));

        if (url.StartsWith(YouTubeApi.FeedUrl + "?channel_id=", StringComparison.Ordinal))
        {
            var channel = Uri.UnescapeDataString(url[(YouTubeApi.FeedUrl.Length + "?channel_id=".Length)..]);
            if (!Feeds.TryGetValue(channel, out var feed))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (feed.Status == HttpStatusCode.OK && feed.ETag is not null && request.Headers.IfNoneMatch.Any(t => t.ToString() == feed.ETag))
                return new HttpResponseMessage(HttpStatusCode.NotModified);
            var response = new HttpResponseMessage(feed.Status) { Content = new StringContent(feed.Body, Encoding.UTF8, "text/xml") };
            if (feed.ETag is not null)
                response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(feed.ETag);
            return response;
        }
        if (url.StartsWith(YouTubeApi.DataApiUrl + "channels?", StringComparison.Ordinal))
        {
            var handle = Uri.UnescapeDataString(url[(url.IndexOf("forHandle=", StringComparison.Ordinal) + "forHandle=".Length)..]);
            if (!headers.ContainsKey(YouTubeApi.ApiKeyHeader))
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = new { code = 403 } }) };
            object[] items = Handles.TryGetValue(handle, out var found) ? [new { kind = "youtube#channel", id = found.ChannelId, snippet = new { title = found.Title } }] : [];
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { kind = "youtube#channelListResponse", items }) };
        }
        if (url == YouTubeApi.TokenUrl)
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { access_token = AccessToken, expires_in = 3599, token_type = "Bearer" }) };
        if (url.StartsWith(YouTubeApi.DataApiUrl + "subscriptions?", StringComparison.Ordinal))
        {
            if (headers.GetValueOrDefault("Authorization") != "Bearer " + AccessToken)
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var items = Subscriptions.Select(s => new { snippet = new { title = s.Title, resourceId = new { kind = "youtube#channel", channelId = s.ChannelId } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { items }) };
        }
        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }
}

/// <summary>An <see cref="ItemHost"/> with <see cref="FakeYouTube"/> as the YouTube HTTP handler and helpers for YouTube libraries.</summary>
internal static class YouTubeHosts
{
    public const string ChannelA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    public const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, FakeYouTube fake) =>
        ItemHost.StartAsync(kind, postgres, s => s.AddHttpClient(YouTubeApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => fake));

    public static async Task<LibraryView> CreateLibraryAsync(ItemHost host, string name = "YouTube")
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = LibraryTypeNames.YouTube, folders = Array.Empty<string>() });
        return await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created);
    }

    /// <summary>A user with access to the given libraries.</summary>
    public static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraries)
    {
        var user = await host.AddUserAsync();
        await using var db = await host.ContextAsync();
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return user;
    }

    public static async Task<YouTubeFollowResponse> FollowAsync(ItemHost host, Guid user, Guid library, params string[] channels) =>
        await host.ReadAsync<YouTubeFollowResponse>(await host.SendAsync(HttpMethod.Post, $"/youtube/libraries/{library}/channels", new { channels }, user));

    public static async Task<IReadOnlyDictionary<string, long>> FetchFeedsAsync(ItemHost host) =>
        await host.Host.Services.GetRequiredService<YouTubeFeedsJob>().FetchAllAsync(null, Ct);

    public static async Task<List<string>> VideoIdsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.YouTubeVideos.AsNoTracking().OrderBy(v => v.VideoId).Select(v => v.VideoId).ToListAsync(Ct);
    }
}
