using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Text.Json;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>An entry of a playlist; without <see cref="PublishedAt"/> it is deleted.</summary>
internal sealed record Entry(string VideoId, string Title, DateTimeOffset? PublishedAt, string Privacy = "public");

/// <summary>The Data API and the channel feeds; every request fails inside a transaction and is logged by a short name.</summary>
internal sealed class FakeYouTube(FakeDatabase db) : HttpMessageHandler
{
    private readonly List<string> _requests = [];

    /// <summary>
    /// <c>subscriptions</c>, <c>playlists</c>, <c>items &lt;playlist&gt;</c> (each with a page number after the first page),
    /// <c>uploads-of &lt;channel&gt;</c>, <c>videos &lt;ids&gt;</c> and <c>feed &lt;channel&gt;</c>.
    /// </summary>
    public IReadOnlyList<string> Requests
    {
        get
        {
            lock (_requests)
                return [.. _requests];
        }
    }

    /// <summary>Runs before the answer to a request of that name and ends with the request.</summary>
    public Func<string, Task>? Before { get; set; }

    public IReadOnlyList<(string ChannelId, string Title)> Subscriptions { get; set; } = [];

    public Dictionary<string, (string Title, IReadOnlyList<Entry> Entries)> Playlists { get; } = [];

    /// <summary>Uploads by channel id, in the playlist <c>UU...</c>.</summary>
    public Dictionary<string, IReadOnlyList<Entry>> Uploads { get; } = [];

    public Dictionary<string, (string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt)> Videos { get; } = [];

    /// <summary>Feeds by channel id; the number of entries is their <c>ETag</c>.</summary>
    public Dictionary<string, IReadOnlyList<(string VideoId, string Title, DateTimeOffset PublishedAt)>> Feeds { get; } = [];

    public int PageSize { get; set; } = 50;

    public HashSet<string> RejectedTokens { get; } = [];

    /// <summary>Answers every request with this status.</summary>
    public HttpStatusCode? Failure { get; set; }

    public bool QuotaExceeded { get; set; }

    public static string UploadsOf(string channelId) => "UU" + channelId[2..];

    /// <summary>Keeps every request of that name waiting; <c>Arrived</c> ends with the first, <c>Release</c> lets them all go on.</summary>
    public (Task Arrived, Action Release) Hold(string name)
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Before = request =>
        {
            if (request != name)
                return Task.CompletedTask;
            arrived.TrySetResult();
            return released.Task;
        };
        return (arrived.Task, () => released.TrySetResult());
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.False(db.InTransaction, "A request to YouTube inside a transaction.");
        var url = request.RequestUri!;
        var query = AccountFixture.Query(url.AbsoluteUri);
        var isFeed = url.AbsoluteUri.StartsWith(YouTubeApi.FeedUrl, StringComparison.Ordinal);
        var resource = isFeed ? "feed" : url.AbsolutePath.Split('/')[^1];
        var page = query.GetValueOrDefault("pageToken");
        var name = string.Join(' ', new[]
        {
            resource switch { "playlistItems" => "items", "channels" => "uploads-of", _ => resource },
            query.GetValueOrDefault("channel_id") ?? query.GetValueOrDefault("playlistId") ?? query.GetValueOrDefault("id"),
            page,
        }.OfType<string>());
        // The answer is what YouTube has when the request arrives.
        var response = Failure is { } failure ? StubHandler.Text(failure, "{}")
            : isFeed ? Feed(query["channel_id"], request)
            : RejectedTokens.Contains(request.Headers.Authorization!.Parameter!) ? StubHandler.Text(HttpStatusCode.Unauthorized, """{"error":{"code":401}}""")
            : QuotaExceeded ? StubHandler.Text(HttpStatusCode.Forbidden, """{"error":{"code":403,"errors":[{"reason":"quotaExceeded"}]}}""")
            : Data(resource, query, page);
        lock (_requests)
            _requests.Add(name);
        if (Before is { } before)
            await before(name).WaitAsync(cancellationToken);
        return response;
    }

    private HttpResponseMessage Data(string resource, Dictionary<string, string> query, string? page) => resource switch
    {
        "subscriptions" => Paged(Subscriptions, page, s => new
        {
            snippet = new
            {
                title = s.Title,
                publishedAt = "2020-01-01T00:00:00Z",
                resourceId = new { channelId = s.ChannelId },
                thumbnails = new { high = new { url = $"https://yt3.ggpht.com/{s.ChannelId}" } },
            },
        }),
        "playlists" => Paged([.. Playlists], page, p => new
        {
            id = p.Key,
            snippet = new { title = p.Value.Title },
            contentDetails = new { itemCount = p.Value.Entries.Count },
        }),
        "channels" => Json(new
        {
            items = query["id"].Split(',').Where(Uploads.ContainsKey).Select(id => new { id, contentDetails = new { relatedPlaylists = new { uploads = UploadsOf(id) } } }),
        }),
        "playlistItems" => Items(query["playlistId"], page),
        "videos" => Json(new
        {
            items = query["id"].Split(',').Where(Videos.ContainsKey).Select(id => new
            {
                id,
                snippet = new { title = Videos[id].Title, channelId = Videos[id].ChannelId, channelTitle = Videos[id].ChannelTitle, publishedAt = Text(Videos[id].PublishedAt) },
                contentDetails = new { duration = "PT10M" },
            }),
        }),
        _ => throw new InvalidOperationException($"Unknown resource {resource}."),
    };

    private HttpResponseMessage Items(string playlistId, string? page)
    {
        var entries = Playlists.TryGetValue(playlistId, out var playlist) ? playlist.Entries : Uploads.FirstOrDefault(u => UploadsOf(u.Key) == playlistId).Value;
        return entries is null
            ? StubHandler.Text(HttpStatusCode.NotFound, """{"error":{"code":404,"errors":[{"reason":"playlistNotFound"}]}}""")
            : Paged(entries, page, e => new
            {
                snippet = new { title = e.Title, videoOwnerChannelId = "UCownerownerownerownerow", videoOwnerChannelTitle = "Owner" },
                contentDetails = new { videoId = e.VideoId, videoPublishedAt = e.PublishedAt is { } at ? Text(at) : null },
                status = new { privacyStatus = e.Privacy },
            });
    }

    private HttpResponseMessage Feed(string channelId, HttpRequestMessage request)
    {
        if (!Feeds.TryGetValue(channelId, out var entries))
            return StubHandler.Text(HttpStatusCode.NotFound, "");
        var tag = $"\"{entries.Count}\"";
        if (request.Headers.IfNoneMatch.Any(t => t.Tag == tag))
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        var xml = string.Concat(entries.Select(e =>
            $"<entry><yt:videoId>{e.VideoId}</yt:videoId><title>{SecurityElement.Escape(e.Title)}</title><published>{Text(e.PublishedAt)}</published></entry>"));
        var response = StubHandler.Text(HttpStatusCode.OK,
            $"""<feed xmlns:yt="http://www.youtube.com/xml/schemas/2015" xmlns="http://www.w3.org/2005/Atom"><title>Feed</title>{xml}</feed>""", "text/xml");
        response.Headers.ETag = new EntityTagHeaderValue(tag);
        return response;
    }

    private HttpResponseMessage Paged<T>(IReadOnlyList<T> all, string? page, Func<T, object> item)
    {
        var number = page is null ? 0 : int.Parse(page, CultureInfo.InvariantCulture);
        var next = (number + 1) * PageSize < all.Count ? (number + 1).ToString(CultureInfo.InvariantCulture) : null;
        return Json(new { nextPageToken = next, items = all.Skip(number * PageSize).Take(PageSize).Select(item) });
    }

    private static string Text(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static HttpResponseMessage Json(object value) => StubHandler.Text(HttpStatusCode.OK, JsonSerializer.Serialize(value));
}
