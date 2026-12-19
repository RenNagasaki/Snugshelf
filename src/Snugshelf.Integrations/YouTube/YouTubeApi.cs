using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using Snugshelf.Core.Entities;

namespace Snugshelf.Integrations.YouTube;

public enum YouTubeFeedStatus
{
    Ok,
    NotModified,
    NotFound,
    Malformed,
    Unreachable,
}

/// <summary>Answer of a conditional feed request; <see cref="Feed"/>, <see cref="ETag"/> and <see cref="LastModified"/> only with <see cref="YouTubeFeedStatus.Ok"/>.</summary>
public sealed record YouTubeFeedFetch(YouTubeFeedStatus Status, YouTubeFeed? Feed = null, string? ETag = null, string? LastModified = null);

/// <summary>How a Data API call ended. <see cref="QuotaExceeded"/> also while the quota gate is closed (no request sent).</summary>
public enum YouTubeCallStatus
{
    Ok,
    QuotaExceeded,
    Unauthorized,
    NotFound,
    Failed,
}

public sealed record YouTubeCall<T>(YouTubeCallStatus Status, T? Value)
{
    public bool IsOk => Status == YouTubeCallStatus.Ok;

    public static YouTubeCall<T> Ok(T value) => new(YouTubeCallStatus.Ok, value);

    public YouTubeCall<TOther> As<TOther>() => new(Status, default);
}

/// <summary>How a token request ended; the three OAuth errors that need a new consent are told apart (D164 (2)).</summary>
public enum YouTubeTokenStatus
{
    Ok,
    InvalidGrant,
    InvalidClient,
    UnauthorizedClient,
    Failed,
}

public sealed record YouTubeTokens(string AccessToken, int ExpiresInSeconds, string? RefreshToken);

public sealed record YouTubeTokenAnswer(YouTubeTokenStatus Status, YouTubeTokens? Tokens = null);

/// <summary>The account's own channel (<c>channels.list mine=true</c>).</summary>
public sealed record YouTubeOwnChannel(string ChannelId, string Title);

/// <summary>One subscription: the channel, its avatar on YouTube's image hosts and when the user subscribed.</summary>
public sealed record YouTubeSubscription(string ChannelId, string Title, string? ThumbUrl, DateTimeOffset SubscribedAt);

/// <summary><see cref="Complete"/> false = cut at <see cref="YouTubeApi.MaxSubscriptionPages"/>.</summary>
public sealed record YouTubeSubscriptionList(IReadOnlyList<YouTubeSubscription> Items, bool Complete);

public sealed record YouTubePlaylistInfo(string PlaylistId, string Title, string? ThumbUrl, int ItemCount);

/// <summary><see cref="Complete"/> false = cut at <see cref="YouTubeApi.MaxPlaylistPages"/>.</summary>
public sealed record YouTubePlaylistList(IReadOnlyList<YouTubePlaylistInfo> Items, bool Complete);

/// <summary>A playable entry of a playlist (private and deleted entries are skipped).</summary>
public sealed record YouTubePlaylistEntry(string VideoId, string Title, string? ChannelId, string? ChannelTitle, DateTimeOffset PublishedAt);

public sealed record YouTubePlaylistPage(IReadOnlyList<YouTubePlaylistEntry> Entries, string? NextPageToken);

public sealed record YouTubeVideoInfo(string VideoId, string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt, int? DurationSeconds);

/// <summary>
/// The only HTTP access to YouTube and Google (D155 (i), D164), named <see cref="HttpClient"/> <see cref="HttpClientName"/>
/// (tests replace its handler): channel RSS feeds (no quota), the OAuth token, refresh and revoke endpoints, and Data API v3
/// reads with the user's access token as <c>Bearer</c> only (no key). A <c>403 quotaExceeded</c> closes
/// <see cref="YouTubeQuota"/> until the next reset, <c>rateLimitExceeded</c> is retried once.
/// </summary>
public sealed class YouTubeApi(IHttpClientFactory http, YouTubeQuota quota)
{
    public const string HttpClientName = "youtube";

    public const string FeedUrl = "https://www.youtube.com/feeds/videos.xml";

    public const string DataApiUrl = "https://www.googleapis.com/youtube/v3/";

    public const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";

    public const string TokenUrl = "https://oauth2.googleapis.com/token";

    public const string RevokeUrl = "https://oauth2.googleapis.com/revoke";

    public const string ReadOnlyScope = "https://www.googleapis.com/auth/youtube.readonly";

    public const int MaxSubscriptionPages = 40;

    public const int MaxPlaylistPages = 10;

    public const int MaxPlaylistEntryPages = 20;

    public const int BatchSize = 50;

    private const long MaxJsonBytes = 4 * 1024 * 1024;

    private static readonly HashSet<string> ChannelImageHosts = new(StringComparer.OrdinalIgnoreCase) { "yt3.ggpht.com", "yt3.googleusercontent.com" };

    public static string ThumbnailUrl(string videoId) => $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg";

    public async Task<YouTubeFeedFetch> FetchFeedAsync(string channelId, string? etag, string? lastModified, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{FeedUrl}?channel_id={Uri.EscapeDataString(channelId)}");
        if (etag is not null && EntityTagHeaderValue.TryParse(etag, out var tag))
            request.Headers.IfNoneMatch.Add(tag);
        if (lastModified is not null && DateTimeOffset.TryParse(lastModified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var since))
            request.Headers.IfModifiedSince = since;
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotModified)
                return new YouTubeFeedFetch(YouTubeFeedStatus.NotModified);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                return new YouTubeFeedFetch(YouTubeFeedStatus.NotFound);
            if (!response.IsSuccessStatusCode)
                return new YouTubeFeedFetch(YouTubeFeedStatus.Unreachable);
            if (response.Content.Headers.ContentLength > YouTubeFeedParser.MaxCharacters)
                return new YouTubeFeedFetch(YouTubeFeedStatus.Malformed);
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var feed = YouTubeFeedParser.Parse(body);
            if (feed is null || (feed.ChannelId is { } id && id != channelId))
                return new YouTubeFeedFetch(YouTubeFeedStatus.Malformed);
            var tagText = response.Headers.ETag?.ToString();
            return new YouTubeFeedFetch(YouTubeFeedStatus.Ok, feed, tagText is { Length: > 0 and <= 300 } ? tagText : null,
                response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture));
        }
        catch (HttpRequestException)
        {
            return new YouTubeFeedFetch(YouTubeFeedStatus.Unreachable);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new YouTubeFeedFetch(YouTubeFeedStatus.Unreachable);
        }
    }

    /// <summary>Exchanges an authorization code (with the PKCE verifier) for an access and a refresh token.</summary>
    public Task<YouTubeTokenAnswer> ExchangeCodeAsync(string code, string clientId, string clientSecret, string redirectUri, string verifier,
        CancellationToken cancellationToken) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["code"] = code,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri,
            ["grant_type"] = "authorization_code",
            ["code_verifier"] = verifier,
        }, cancellationToken);

    /// <summary>A new access token for a stored refresh token.</summary>
    public Task<YouTubeTokenAnswer> RefreshAsync(string refreshToken, string clientId, string clientSecret, CancellationToken cancellationToken) =>
        TokenAsync(new Dictionary<string, string>
        {
            ["refresh_token"] = refreshToken,
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["grant_type"] = "refresh_token",
        }, cancellationToken);

    /// <summary>Revokes a token at Google (a refresh token ends every access token of the grant). <c>true</c> on 200.</summary>
    public async Task<bool> RevokeAsync(string token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RevokeUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
        };
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return false;
        }
    }

    /// <summary><c>channels.list mine=true part=snippet</c>; <c>Ok(null)</c> for an account without a channel.</summary>
    public async Task<YouTubeCall<YouTubeOwnChannel?>> OwnChannelAsync(string accessToken, CancellationToken cancellationToken)
    {
        var call = await GetAsync($"{DataApiUrl}channels?part=snippet&mine=true", accessToken, cancellationToken).ConfigureAwait(false);
        if (!call.IsOk)
            return call.As<YouTubeOwnChannel?>();
        var own = Items(call.Value).Select(item => String(item, "id") is { } id && YouTubeIds.IsChannelId(id)
                ? new YouTubeOwnChannel(id, Title(item) ?? id)
                : null)
            .OfType<YouTubeOwnChannel>().FirstOrDefault();
        return YouTubeCall<YouTubeOwnChannel?>.Ok(own);
    }

    /// <summary><c>channels.list id=&lt;ids&gt; part=contentDetails</c> in batches of 50: channel id to its uploads playlist.</summary>
    public async Task<YouTubeCall<IReadOnlyDictionary<string, string>>> UploadsPlaylistsAsync(string accessToken, IReadOnlyCollection<string> channelIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(channelIds);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in channelIds.Chunk(BatchSize))
        {
            var ids = string.Join(',', batch.Select(Uri.EscapeDataString));
            var call = await GetAsync($"{DataApiUrl}channels?part=contentDetails&id={ids}&maxResults={BatchSize}", accessToken, cancellationToken)
                .ConfigureAwait(false);
            if (!call.IsOk)
                return call.As<IReadOnlyDictionary<string, string>>();
            foreach (var item in Items(call.Value))
            {
                if (String(item, "id") is { } id && Path(item, "contentDetails", "relatedPlaylists", "uploads") is { } uploads && YouTubeIds.IsPlaylistId(uploads))
                    result[id] = uploads;
            }
        }
        return YouTubeCall<IReadOnlyDictionary<string, string>>.Ok(result);
    }

    /// <summary><c>subscriptions.list mine=true part=snippet</c>, 50 per page, at most <see cref="MaxSubscriptionPages"/> pages, one entry per channel.</summary>
    public async Task<YouTubeCall<YouTubeSubscriptionList>> SubscriptionsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var result = new List<YouTubeSubscription>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? page = null;
        for (var n = 0; n < MaxSubscriptionPages; n++)
        {
            var call = await GetAsync($"{DataApiUrl}subscriptions?part=snippet&mine=true&maxResults={BatchSize}{PageQuery(page)}", accessToken, cancellationToken)
                .ConfigureAwait(false);
            if (!call.IsOk)
                return call.As<YouTubeSubscriptionList>();
            foreach (var item in Items(call.Value))
            {
                var id = Path(item, "snippet", "resourceId", "channelId");
                if (!YouTubeIds.IsChannelId(id) || !seen.Add(id!))
                    continue;
                var subscribedAt = Date(Path(item, "snippet", "publishedAt")) ?? DateTimeOffset.MinValue;
                result.Add(new YouTubeSubscription(id!, Title(item) ?? id!, ChannelImage(item), subscribedAt));
            }
            page = String(call.Value, "nextPageToken");
            if (string.IsNullOrEmpty(page))
                return YouTubeCall<YouTubeSubscriptionList>.Ok(new YouTubeSubscriptionList(result, true));
        }
        return YouTubeCall<YouTubeSubscriptionList>.Ok(new YouTubeSubscriptionList(result, false));
    }

    /// <summary><c>playlists.list mine=true part=snippet,contentDetails</c>, at most <see cref="MaxPlaylistPages"/> pages.</summary>
    public async Task<YouTubeCall<YouTubePlaylistList>> PlaylistsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var result = new List<YouTubePlaylistInfo>();
        string? page = null;
        for (var n = 0; n < MaxPlaylistPages; n++)
        {
            var call = await GetAsync($"{DataApiUrl}playlists?part=snippet,contentDetails&mine=true&maxResults={BatchSize}{PageQuery(page)}", accessToken,
                cancellationToken).ConfigureAwait(false);
            if (!call.IsOk)
                return call.As<YouTubePlaylistList>();
            foreach (var item in Items(call.Value))
            {
                if (String(item, "id") is not { } id || !YouTubeIds.IsPlaylistId(id))
                    continue;
                var count = item.TryGetProperty("contentDetails", out var details) && details.ValueKind == JsonValueKind.Object
                    && details.TryGetProperty("itemCount", out var c) && c.TryGetInt32(out var value) ? value : 0;
                result.Add(new YouTubePlaylistInfo(id, Title(item) ?? id, VideoImage(item), count));
            }
            page = String(call.Value, "nextPageToken");
            if (string.IsNullOrEmpty(page))
                return YouTubeCall<YouTubePlaylistList>.Ok(new YouTubePlaylistList(result, true));
        }
        return YouTubeCall<YouTubePlaylistList>.Ok(new YouTubePlaylistList(result, false));
    }

    /// <summary>
    /// One page (50) of <c>playlistItems.list part=snippet,contentDetails,status</c>. Entries that are private or have no
    /// <c>contentDetails.videoPublishedAt</c> (deleted or not accessible) are skipped. <see cref="YouTubeCallStatus.NotFound"/>
    /// for an unknown playlist.
    /// </summary>
    public async Task<YouTubeCall<YouTubePlaylistPage>> PlaylistItemsAsync(string accessToken, string playlistId, string? pageToken,
        CancellationToken cancellationToken)
    {
        var call = await GetAsync(
            $"{DataApiUrl}playlistItems?part=snippet,contentDetails,status&playlistId={Uri.EscapeDataString(playlistId)}&maxResults={BatchSize}{PageQuery(pageToken)}",
            accessToken, cancellationToken).ConfigureAwait(false);
        if (!call.IsOk)
            return call.As<YouTubePlaylistPage>();
        var entries = new List<YouTubePlaylistEntry>();
        foreach (var item in Items(call.Value))
        {
            var videoId = Path(item, "contentDetails", "videoId");
            var published = Date(Path(item, "contentDetails", "videoPublishedAt"));
            if (!YouTubeIds.IsVideoId(videoId) || published is null || Path(item, "status", "privacyStatus") == "private")
                continue;
            entries.Add(new YouTubePlaylistEntry(videoId!, Title(item) ?? videoId!, Path(item, "snippet", "videoOwnerChannelId"),
                Clip(Path(item, "snippet", "videoOwnerChannelTitle")), published.Value));
        }
        var next = String(call.Value, "nextPageToken");
        return YouTubeCall<YouTubePlaylistPage>.Ok(new YouTubePlaylistPage(entries, string.IsNullOrEmpty(next) ? null : next));
    }

    /// <summary><c>videos.list part=snippet,contentDetails</c> in batches of 50; ids YouTube does not answer are missing from the map.</summary>
    public async Task<YouTubeCall<IReadOnlyDictionary<string, YouTubeVideoInfo>>> VideosAsync(string accessToken, IReadOnlyCollection<string> videoIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videoIds);
        var result = new Dictionary<string, YouTubeVideoInfo>(StringComparer.Ordinal);
        foreach (var batch in videoIds.Chunk(BatchSize))
        {
            var ids = string.Join(',', batch.Select(Uri.EscapeDataString));
            var call = await GetAsync($"{DataApiUrl}videos?part=snippet,contentDetails&id={ids}&maxResults={BatchSize}", accessToken, cancellationToken)
                .ConfigureAwait(false);
            if (!call.IsOk)
                return call.As<IReadOnlyDictionary<string, YouTubeVideoInfo>>();
            foreach (var item in Items(call.Value))
            {
                if (String(item, "id") is not { } id || !YouTubeIds.IsVideoId(id))
                    continue;
                var channel = Path(item, "snippet", "channelId") ?? "";
                result[id] = new YouTubeVideoInfo(id, Title(item) ?? id, channel, Clip(Path(item, "snippet", "channelTitle")) ?? channel,
                    Date(Path(item, "snippet", "publishedAt")) ?? DateTimeOffset.MinValue, Duration(Path(item, "contentDetails", "duration")));
            }
        }
        return YouTubeCall<IReadOnlyDictionary<string, YouTubeVideoInfo>>.Ok(result);
    }

    private static string PageQuery(string? page) => page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page);

    private async Task<YouTubeCall<JsonElement>> GetAsync(string url, string accessToken, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (quota.IsExceeded)
                return new YouTubeCall<JsonElement>(YouTubeCallStatus.QuotaExceeded, default);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var (status, json) = await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);
            if (status == 200 && json is { } root)
                return YouTubeCall<JsonElement>.Ok(root);
            var reason = json is { } error ? ErrorReason(error) : null;
            if (status == 403 && reason is "quotaExceeded" or "dailyLimitExceeded")
            {
                quota.Close();
                return new YouTubeCall<JsonElement>(YouTubeCallStatus.QuotaExceeded, default);
            }
            if (status is 403 or 429 && reason is "rateLimitExceeded" or "userRateLimitExceeded" && attempt == 0)
                continue;
            return new YouTubeCall<JsonElement>(status switch
            {
                401 => YouTubeCallStatus.Unauthorized,
                404 => YouTubeCallStatus.NotFound,
                _ => YouTubeCallStatus.Failed,
            }, default);
        }
    }

    private async Task<YouTubeTokenAnswer> TokenAsync(Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl) { Content = new FormUrlEncodedContent(form) };
        var (status, json) = await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);
        if (json is not { } root)
            return new YouTubeTokenAnswer(YouTubeTokenStatus.Failed);
        if (status != 200)
        {
            return new YouTubeTokenAnswer(String(root, "error") switch
            {
                "invalid_grant" => YouTubeTokenStatus.InvalidGrant,
                "invalid_client" => YouTubeTokenStatus.InvalidClient,
                "unauthorized_client" => YouTubeTokenStatus.UnauthorizedClient,
                _ => YouTubeTokenStatus.Failed,
            });
        }
        if (String(root, "access_token") is not { Length: > 0 } access)
            return new YouTubeTokenAnswer(YouTubeTokenStatus.Failed);
        var expires = root.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var seconds) ? seconds : 3600;
        return new YouTubeTokenAnswer(YouTubeTokenStatus.Ok, new YouTubeTokens(access, expires, String(root, "refresh_token") is { Length: > 0 } r ? r : null));
    }

    private static string? ErrorReason(JsonElement root)
    {
        if (!root.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object
            || !error.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
            return null;
        return errors.EnumerateArray().Select(e => String(e, "reason")).FirstOrDefault(r => r is not null);
    }

    private static IEnumerable<JsonElement> Items(JsonElement root) =>
        root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? Path(JsonElement element, params string[] names)
    {
        for (var i = 0; i < names.Length - 1; i++)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(names[i], out element))
                return null;
        }
        return String(element, names[^1]);
    }

    private static DateTimeOffset? Date(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at.ToUniversalTime() : null;

    private static int? Duration(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        try
        {
            return (int)Math.Min(int.MaxValue, XmlConvert.ToTimeSpan(value).TotalSeconds);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string? Title(JsonElement item) => Clip(Path(item, "snippet", "title"));

    private static string? Thumb(JsonElement item)
    {
        foreach (var size in new[] { "high", "medium", "default" })
        {
            if (Path(item, "snippet", "thumbnails", size, "url") is { } url)
                return url;
        }
        return null;
    }

    private static string? ChannelImage(JsonElement item) =>
        Thumb(item) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && ChannelImageHosts.Contains(uri.Host)
            ? url
            : null;

    private static string? VideoImage(JsonElement item) =>
        Thumb(item) is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "i.ytimg.com", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;

    private static string? Clip(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        return text.Length <= YouTubeLimits.MaxTitleLength ? text : text[..YouTubeLimits.MaxTitleLength];
    }

    private async Task<(int Status, JsonElement? Json)> SendJsonAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (response.Content.Headers.ContentLength > MaxJsonBytes)
                return (status, null);
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return (status, document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null);
        }
        catch (JsonException)
        {
            return (0, null);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (0, null);
        }
    }
}

/// <summary>
/// The Data API quota gate (D164 (3)): after a <c>quotaExceeded</c> no Data API request goes out until the next midnight
/// Pacific time, when Google resets the daily quota. Feeds are not affected.
/// </summary>
public sealed class YouTubeQuota(TimeProvider time)
{
    private static readonly TimeZoneInfo Pacific = FindPacific();

    private long _closedUntilTicks;

    public bool IsExceeded => time.GetUtcNow().UtcTicks < Interlocked.Read(ref _closedUntilTicks);

    public DateTimeOffset? ClosedUntil => IsExceeded ? new DateTimeOffset(Interlocked.Read(ref _closedUntilTicks), TimeSpan.Zero) : null;

    public void Close() => Interlocked.Exchange(ref _closedUntilTicks, NextReset(time.GetUtcNow()).UtcTicks);

    /// <summary>The next midnight in <c>America/Los_Angeles</c> after <paramref name="now"/>.</summary>
    public static DateTimeOffset NextReset(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Pacific);
        var midnight = local.Date.AddDays(1);
        return new DateTimeOffset(midnight, Pacific.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static TimeZoneInfo FindPacific()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Pacific", TimeSpan.FromHours(-8), "Pacific", "Pacific");
        }
    }
}
