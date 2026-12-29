using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Data.Notifications;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>
/// Recorded-shape answers of YouTube and Google (values invented): channel feeds per channel id with status, body and
/// <c>ETag</c>; the OAuth token, refresh and revoke endpoints; Data API <c>channels</c> (own channel and uploads
/// playlists), <c>subscriptions</c>, <c>playlists</c>, <c>playlistItems</c> and <c>videos</c>, all only with the bearer
/// access token. Every request is logged. Unknown URLs answer 404.
/// </summary>
internal sealed class FakeYouTube : HttpMessageHandler
{
    public sealed record Call(HttpMethod Method, string Url, IReadOnlyDictionary<string, string> Headers, string? Body);

    public sealed record FeedAnswer(HttpStatusCode Status, string Body = "", string? ETag = null);

    public sealed record Subscription(string ChannelId, string Title, DateTimeOffset SubscribedAt);

    /// <summary>An entry of a playlist; <see cref="PublishedAt"/> <c>null</c> = deleted.</summary>
    public sealed record Entry(string VideoId, string Title, DateTimeOffset? PublishedAt, string Privacy = "public");

    public sealed record Playlist(string Title, IReadOnlyList<Entry> Entries);

    public sealed record Video(string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt);

    public const string ClientId = "client-1.apps.example";
    public const string ClientSecret = "GOCSPX-test-secret-value";

    public const string FeedUrl = "https://www.youtube.com/feeds/videos.xml";
    public const string DataApiUrl = "https://www.googleapis.com/youtube/v3/";
    public const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenUrl = "https://oauth2.googleapis.com/token";
    public const string RevokeUrl = "https://oauth2.googleapis.com/revoke";
    public const string ReadOnlyScope = "https://www.googleapis.com/auth/youtube.readonly";

    private readonly ConcurrentQueue<Call> _calls = new();

    private readonly TaskCompletionSource _revoked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile Hold? _feedHold;

    /// <summary>Keeps requests waiting: <see cref="Arrived"/> completes with the first one, <see cref="Release"/> lets all pass.</summary>
    public sealed class Hold
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Arrived => _arrived.Task;

        public void Release() => _released.TrySetResult();

        public Task PassAsync(CancellationToken cancellationToken)
        {
            _arrived.TrySetResult();
            return _released.Task.WaitAsync(cancellationToken);
        }
    }

    public ConcurrentDictionary<string, FeedAnswer> Feeds { get; } = new(StringComparer.Ordinal);

    public string RefreshToken { get; set; } = "1//fake-rt";

    public string AccessToken { get; set; } = "ya29.fake-access-31337";

    /// <summary>OAuth error of the next refreshes (<c>invalid_grant</c>, <c>invalid_client</c>, ...), <c>null</c> = success.</summary>
    public string? RefreshError { get; set; }

    public bool ExchangeWithoutRefreshToken { get; set; }

    public HttpStatusCode RevokeStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Runs before a revoke is answered.</summary>
    public Func<Task>? BeforeRevoke { get; set; }

    /// <summary>Completes with the first answered revoke.</summary>
    public Task Revoked => _revoked.Task;

    public (string ChannelId, string Title)? OwnChannel { get; set; } = ("UCownownownownownownownw", "Mein Kanal");

    public IReadOnlyList<Subscription> Subscriptions { get; set; } = [];

    public int PageSize { get; set; } = 50;

    /// <summary>Own playlists by id.</summary>
    public ConcurrentDictionary<string, Playlist> Playlists { get; } = new(StringComparer.Ordinal);

    /// <summary>Uploads by channel id, served as playlist <c>UU...</c>.</summary>
    public ConcurrentDictionary<string, IReadOnlyList<Entry>> Uploads { get; } = new(StringComparer.Ordinal);

    public ConcurrentDictionary<string, Video> Videos { get; } = new(StringComparer.Ordinal);

    public bool QuotaExceeded { get; set; }

    public IReadOnlyList<Call> Calls => [.. _calls];

    public IReadOnlyList<Call> FeedCalls => [.. _calls.Where(c => c.Url.StartsWith(FeedUrl, StringComparison.Ordinal))];

    public IReadOnlyList<Call> DataCalls => [.. _calls.Where(c => c.Url.StartsWith(DataApiUrl, StringComparison.Ordinal))];

    public int DataCallsTo(string resource) => DataCalls.Count(c => c.Url.StartsWith(DataApiUrl + resource + "?", StringComparison.Ordinal));

    public void ClearCalls() => _calls.Clear();

    /// <summary>Every channel feed request from now on waits for <see cref="Hold.Release"/>.</summary>
    public Hold HoldFeeds() => _feedHold = new Hold();

    public static string UploadsOf(string channelId) => "UU" + channelId[2..];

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

        if (url.StartsWith(FeedUrl + "?channel_id=", StringComparison.Ordinal))
        {
            if (_feedHold is { } hold)
                await hold.PassAsync(cancellationToken);
            return FeedAnswerFor(Uri.UnescapeDataString(url[(FeedUrl.Length + "?channel_id=".Length)..]), request);
        }
        if (url == TokenUrl)
            return Token(Form(body));
        if (url == RevokeUrl)
        {
            if (BeforeRevoke is { } before)
                await before();
            _revoked.TrySetResult();
            return new HttpResponseMessage(RevokeStatus) { Content = JsonContent.Create(new { }) };
        }
        if (!url.StartsWith(DataApiUrl, StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (headers.GetValueOrDefault("Authorization") != "Bearer " + AccessToken || url.Contains("key=", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { error = new { code = 401 } }) };
        if (QuotaExceeded)
        {
            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = JsonContent.Create(new { error = new { code = 403, errors = new[] { new { domain = "youtube.quota", reason = "quotaExceeded" } } } }),
            };
        }
        var resource = url[DataApiUrl.Length..url.IndexOf('?', StringComparison.Ordinal)];
        var query = Form(request.RequestUri.Query.TrimStart('?'));
        var page = query.TryGetValue("pageToken", out var token) ? int.Parse(token, System.Globalization.CultureInfo.InvariantCulture) : 0;
        return resource switch
        {
            "channels" when query.ContainsKey("mine") => Json(new
            {
                items = OwnChannel is { } own ? new object[] { new { id = own.ChannelId, snippet = new { title = own.Title } } } : [],
            }),
            "channels" => Json(new
            {
                items = query["id"].Split(',').Where(Uploads.ContainsKey)
                    .Select(id => new { id, contentDetails = new { relatedPlaylists = new { uploads = UploadsOf(id) } } }),
            }),
            "subscriptions" => Paged(Subscriptions, page, s => new
            {
                snippet = new
                {
                    title = s.Title,
                    publishedAt = s.SubscribedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    resourceId = new { kind = "youtube#channel", channelId = s.ChannelId },
                    thumbnails = new { high = new { url = $"https://yt3.ggpht.com/{s.ChannelId}=s800" } },
                },
            }),
            "playlists" => Paged([.. Playlists.OrderBy(p => p.Key, StringComparer.Ordinal)], page, p => new
            {
                id = p.Key,
                snippet = new { title = p.Value.Title, thumbnails = new { high = new { url = "https://i.ytimg.com/vi/x/hqdefault.jpg" } } },
                contentDetails = new { itemCount = p.Value.Entries.Count },
            }),
            "playlistItems" => PlaylistItems(query["playlistId"], page),
            "videos" => Json(new
            {
                items = query["id"].Split(',').Where(Videos.ContainsKey).Select(id => new
                {
                    id,
                    snippet = new
                    {
                        title = Videos[id].Title,
                        channelId = Videos[id].ChannelId,
                        channelTitle = Videos[id].ChannelTitle,
                        publishedAt = Videos[id].PublishedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    },
                    contentDetails = new { duration = "PT10M" },
                }),
            }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    private HttpResponseMessage FeedAnswerFor(string channel, HttpRequestMessage request)
    {
        if (!Feeds.TryGetValue(channel, out var feed))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        if (feed.Status == HttpStatusCode.OK && feed.ETag is not null && request.Headers.IfNoneMatch.Any(t => t.ToString() == feed.ETag))
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        var response = new HttpResponseMessage(feed.Status) { Content = new StringContent(feed.Body, Encoding.UTF8, "text/xml") };
        if (feed.ETag is not null)
            response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(feed.ETag);
        return response;
    }

    private HttpResponseMessage Token(Dictionary<string, string> form)
    {
        if (form.GetValueOrDefault("grant_type") == "refresh_token")
        {
            if (RefreshError is { } error)
                return new HttpResponseMessage(error == "invalid_client" ? HttpStatusCode.Unauthorized : HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error }) };
            if (form.GetValueOrDefault("refresh_token") != RefreshToken)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_grant" }) };
            return Json(new { access_token = AccessToken, expires_in = 3599, token_type = "Bearer" });
        }
        return ExchangeWithoutRefreshToken
            ? Json(new { access_token = AccessToken, expires_in = 3599, token_type = "Bearer" })
            : Json(new { access_token = AccessToken, expires_in = 3599, refresh_token = RefreshToken, token_type = "Bearer" });
    }

    private HttpResponseMessage PlaylistItems(string playlistId, int page)
    {
        IReadOnlyList<Entry>? entries = Playlists.TryGetValue(playlistId, out var playlist) ? playlist.Entries : null;
        entries ??= Uploads.FirstOrDefault(u => UploadsOf(u.Key) == playlistId).Value;
        if (entries is null)
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = new { code = 404, errors = new[] { new { reason = "playlistNotFound" } } } }) };
        return Paged(entries, page, (e, i) => new
        {
            snippet = new { title = e.Title, position = i },
            contentDetails = new { videoId = e.VideoId, videoPublishedAt = e.PublishedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
            status = new { privacyStatus = e.Privacy },
        });
    }

    private HttpResponseMessage Paged<T>(IReadOnlyList<T> all, int page, Func<T, object> item) => Paged(all, page, (x, _) => item(x));

    private HttpResponseMessage Paged<T>(IReadOnlyList<T> all, int page, Func<T, int, object> item)
    {
        var items = all.Skip(page * PageSize).Take(PageSize).Select((x, i) => item(x, page * PageSize + i)).ToList();
        return (page + 1) * PageSize < all.Count
            ? Json(new { nextPageToken = (page + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), items })
            : Json(new { items });
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static Dictionary<string, string> Form(string? body) =>
        (body ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "", StringComparer.Ordinal);
}

/// <summary>
/// A user with a linked account and access to a YouTube library, by default at <see cref="YouTubeHosts.Start"/> and linked
/// through the consent round trip a day before; <see cref="Fake"/> has logged no call yet and nothing is cached any more.
/// </summary>
internal sealed record YouTubeScene(ItemHost Host, FakeYouTube Fake, FakeTimeProvider Clock, Guid Library, Guid User) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Host.DisposeAsync();

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string rest, object? body = null, Guid? user = null) =>
        Host.SendAsync(method, $"/youtube/libraries/{Library}{rest}", body, user ?? User);

    public async Task<T> GetAsync<T>(string rest) => await Host.ReadAsync<T>(await SendAsync(HttpMethod.Get, rest));

    public async Task BellAsync(string channel, bool on, Guid? user = null) =>
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/channels/{channel}/bell", new { on }, user)).StatusCode);

    public async Task WatchedAsync(string video, Guid? user = null) =>
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, $"/videos/{video}/state", new { watched = true }, user)).StatusCode);
}

/// <summary>
/// An <see cref="ItemHost"/> with <see cref="FakeYouTube"/> as the YouTube HTTP handler and a fake clock, plus helpers for
/// YouTube libraries and links.
/// </summary>
internal static class YouTubeHosts
{
    public const string ChannelA = "UCaaaaaaaaaaaaaaaaaaaaaa";
    public const string ChannelB = "UCbbbbbbbbbbbbbbbbbbbbbb";
    public const string ChannelC = "UCcccccccccccccccccccccc";

    public static readonly DateTimeOffset Start = new(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static FakeTimeProvider Clock() => new(Start);

    public static Task<ItemHost> StartAsync(DatabaseKind kind, PostgresFixture postgres, FakeYouTube fake, FakeTimeProvider? clock = null,
        Action<IServiceCollection>? services = null) =>
        ItemHost.StartAsync(kind, postgres, s =>
        {
            Configure(s, fake, clock ?? Clock());
            services?.Invoke(s);
        });

    /// <summary>The service changes every YouTube test host gets (also for <c>ViewScene</c>, which brings its own clock).</summary>
    public static void Configure(IServiceCollection services, FakeYouTube fake, FakeTimeProvider? clock = null)
    {
        services.AddHttpClient(YouTubeBackend.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => fake);
        if (clock is not null)
            services.AddSingleton<TimeProvider>(clock);
    }

    public static async Task<YouTubeScene> LinkedSceneAsync(DatabaseKind kind, PostgresFixture postgres, FakeYouTube fake, DateTimeOffset? linkedAt = null,
        DateTimeOffset? now = null, bool access = true, Action<IServiceCollection>? services = null)
    {
        var clock = new FakeTimeProvider(linkedAt ?? Start.AddDays(-1));
        var host = await StartAsync(kind, postgres, fake, clock, services);
        try
        {
            var user = await UserAsync(host);
            await ConfigureClientAsync(host);
            // Linked before a YouTube library exists: the link starts no feed job.
            Assert.Equal("/account/youtube", await LinkAsync(host, user));
            var library = await CreateLibraryAsync(host);
            if (access)
                await GrantAsync(host, user, library.Id);
            YouTubeBackend.MoveClock(clock, now ?? Start);
            fake.ClearCalls();
            return new YouTubeScene(host, fake, clock, library.Id, user);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    public static async Task<LibraryView> CreateLibraryAsync(ItemHost host, string name = "YouTube")
    {
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name, type = "youtube", folders = Array.Empty<string>() });
        return await host.ReadAsync<LibraryView>(response, HttpStatusCode.Created);
    }

    /// <summary>A user with access to the given libraries.</summary>
    public static async Task<Guid> UserAsync(ItemHost host, params Guid[] libraries)
    {
        var user = await host.AddUserAsync();
        await GrantAsync(host, user, libraries);
        return user;
    }

    private static async Task GrantAsync(ItemHost host, Guid user, params Guid[] libraries)
    {
        await using var db = await host.ContextAsync();
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        BrowseSeed.InvalidateVisibility(host);
    }

    public static async Task ConfigureClientAsync(ItemHost host, string clientId = FakeYouTube.ClientId)
    {
        var response = await host.SendAsync(HttpMethod.Put, "/youtube/settings", new { clientId, clientSecret = FakeYouTube.ClientSecret });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public static Dictionary<string, string> Query(string url) =>
        new Uri(url).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]), StringComparer.Ordinal);

    /// <summary>The consent URL of a started link.</summary>
    public static async Task<string> StartLinkAsync(ItemHost host, Guid user)
    {
        var start = await host.ReadAsync<LinkStartAnswer>(await host.SendAsync(HttpMethod.Post, "/youtube/account/link", userId: user));
        return start.Url;
    }

    /// <summary>The whole consent round trip; returns the redirect target of the callback.</summary>
    public static async Task<string> LinkAsync(ItemHost host, Guid user, string code = "auth-code-1")
    {
        var url = await StartLinkAsync(host, user);
        var callback = await host.Client.GetAsync($"/api/v1/youtube/oauth/callback?state={Uri.EscapeDataString(Query(url)["state"])}&code={code}", Ct);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        await host.WaitForIdleAsync(YouTubeBackend.FeedsJobKind);
        return callback.Headers.Location!.ToString();
    }

    /// <summary>An active link stored directly, only for the view tests of other folders; tests here link through <see cref="LinkAsync"/>.</summary>
    public static Task SeedLinkAsync(ItemHost host, Guid user, DateTimeOffset linkedAt) => YouTubeBackend.StoreLinkAsync(host, user, linkedAt);

    public static async Task<AccountAnswer> AccountAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<AccountAnswer>(await host.SendAsync(HttpMethod.Get, "/youtube/account", userId: user));

    public static async Task<NotificationPage> BoxAsync(ItemHost host, Guid user) =>
        await host.ReadAsync<NotificationPage>(await host.SendAsync(HttpMethod.Get, "/notifications", userId: user));

    /// <summary>Every stored notification as recipient and dedupe key, in that order; all have to be YouTube notifications.</summary>
    public static async Task<List<(Guid UserId, string DedupeKey)>> NotifiedAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.UserNotifications.AsNoTracking().Select(n => new { n.UserId, n.Kind, n.DedupeKey }).ToListAsync(Ct);
        Assert.All(rows, n => Assert.Equal(YouTubeBackend.NotificationKind, n.Kind));
        return [.. rows.Select(n => (n.UserId, n.DedupeKey)).OrderBy(n => n.UserId).ThenBy(n => n.DedupeKey, StringComparer.Ordinal)];
    }

    /// <summary>The watched states of every source kind, by user, source kind and id.</summary>
    public static async Task<List<(Guid UserId, string SourceKind, string ExternalId)>> StatesAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.FeedEntryStates.AsNoTracking().Select(s => new { s.UserId, s.SourceKind, s.ExternalId }).ToListAsync(Ct);
        return [.. rows.Select(r => (r.UserId, r.SourceKind, r.ExternalId)).OrderBy(r => r.UserId).ThenBy(r => r.SourceKind, StringComparer.Ordinal)
            .ThenBy(r => r.ExternalId, StringComparer.Ordinal)];
    }

    public static string Video(int n) => $"vid{n:D8}";
}
