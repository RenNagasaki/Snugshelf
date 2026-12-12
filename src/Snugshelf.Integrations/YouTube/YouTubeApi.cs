using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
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

/// <summary>A channel as the Data API names it (handle lookup, subscription list).</summary>
public sealed record YouTubeChannelInfo(string ChannelId, string Title);

/// <summary>
/// The only HTTP access to YouTube and Google (D155 (i)), named <see cref="HttpClient"/> <see cref="HttpClientName"/>
/// (tests replace its handler): channel RSS feeds (no quota), Data API v3 <c>channels.list?forHandle=</c> with the API
/// key in the <c>X-Goog-Api-Key</c> header (never in the query), the OAuth code exchange with PKCE and
/// <c>subscriptions.list?mine=true</c> with the short-lived access token.
/// </summary>
public sealed class YouTubeApi(IHttpClientFactory http)
{
    public const string HttpClientName = "youtube";

    public const string FeedUrl = "https://www.youtube.com/feeds/videos.xml";

    public const string DataApiUrl = "https://www.googleapis.com/youtube/v3/";

    public const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";

    public const string TokenUrl = "https://oauth2.googleapis.com/token";

    public const string ReadOnlyScope = "https://www.googleapis.com/auth/youtube.readonly";

    public const string ApiKeyHeader = "X-Goog-Api-Key";

    /// <summary>At most this many subscription pages (50 each) are read.</summary>
    public const int MaxSubscriptionPages = 40;

    private const long MaxJsonBytes = 2 * 1024 * 1024;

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
            return new YouTubeFeedFetch(YouTubeFeedStatus.Ok, feed, Fits(response.Headers.ETag?.ToString()),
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

    /// <summary><c>channels.list?part=snippet&amp;forHandle=</c> (1 quota unit). 404 <c>youtube.channel_not_found</c> when no channel has the handle.</summary>
    public async Task<YouTubeResult<YouTubeChannelInfo>> ChannelForHandleAsync(string handle, string apiKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{DataApiUrl}channels?part=snippet&forHandle={Uri.EscapeDataString(handle)}");
        request.Headers.Add(ApiKeyHeader, apiKey);
        var (status, json) = await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);
        if (status is 400 or 401 or 403)
            return YouTubeResult<YouTubeChannelInfo>.Fail(StatusCodes.Status502BadGateway, YouTubeErrors.ApiKeyRejected, "The YouTube Data API refused the stored key.");
        if (json is not { } root)
            return YouTubeResult<YouTubeChannelInfo>.Fail(StatusCodes.Status502BadGateway, YouTubeErrors.Unreachable, "YouTube did not answer.");
        var first = Items(root).Select(Channel).OfType<YouTubeChannelInfo>().FirstOrDefault();
        return first is null
            ? YouTubeResult<YouTubeChannelInfo>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.ChannelNotFound, $"No channel has the handle {handle}.")
            : YouTubeResult<YouTubeChannelInfo>.Ok(first);

        static YouTubeChannelInfo? Channel(JsonElement item) =>
            item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && YouTubeChannelInput.IsChannelId(id.GetString())
                ? new YouTubeChannelInfo(id.GetString()!, Title(item) ?? id.GetString()!)
                : null;
    }

    /// <summary>Exchanges an authorization code (with the PKCE verifier) for an access token; <c>null</c> on any failure.</summary>
    public async Task<string?> ExchangeCodeAsync(string code, string clientId, string clientSecret, string redirectUri, string verifier,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = clientId,
                ["client_secret"] = clientSecret,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = verifier,
            }),
        };
        var (status, json) = await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);
        if (status != 200 || json is not { } root)
            return null;
        return root.TryGetProperty("access_token", out var token) && token.ValueKind == JsonValueKind.String && token.GetString() is { Length: > 0 } value
            ? value
            : null;
    }

    /// <summary>Every subscription of the token's account (<c>subscriptions.list?mine=true</c>, paged by 50), deduplicated by channel id.</summary>
    public async Task<IReadOnlyList<YouTubeChannelInfo>?> SubscriptionsAsync(string accessToken, CancellationToken cancellationToken)
    {
        var result = new List<YouTubeChannelInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? page = null;
        for (var n = 0; n < MaxSubscriptionPages; n++)
        {
            var url = $"{DataApiUrl}subscriptions?part=snippet&mine=true&maxResults=50"
                + (page is null ? "" : "&pageToken=" + Uri.EscapeDataString(page));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            var (status, json) = await SendJsonAsync(request, cancellationToken).ConfigureAwait(false);
            if (status != 200 || json is not { } root)
                return null;
            foreach (var item in Items(root))
            {
                if (!item.TryGetProperty("snippet", out var snippet) || snippet.ValueKind != JsonValueKind.Object
                    || !snippet.TryGetProperty("resourceId", out var resource) || resource.ValueKind != JsonValueKind.Object
                    || !resource.TryGetProperty("channelId", out var channel) || channel.ValueKind != JsonValueKind.String)
                    continue;
                var id = channel.GetString();
                if (YouTubeChannelInput.IsChannelId(id) && seen.Add(id!))
                    result.Add(new YouTubeChannelInfo(id!, Title(item) ?? id!));
            }
            page = root.TryGetProperty("nextPageToken", out var next) && next.ValueKind == JsonValueKind.String ? next.GetString() : null;
            if (string.IsNullOrEmpty(page))
                break;
        }
        return result;
    }

    private static IEnumerable<JsonElement> Items(JsonElement root) =>
        root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array ? items.EnumerateArray() : [];

    private static string? Title(JsonElement item)
    {
        if (!item.TryGetProperty("snippet", out var snippet) || snippet.ValueKind != JsonValueKind.Object
            || !snippet.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String)
            return null;
        return Clip(title.GetString()?.Trim());
    }

    private static string? Fits(string? value) => value is { Length: > 0 and <= YouTubeChannel.MaxETagLength } ? value : null;

    private static string? Clip(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        return value.Length <= YouTubeChannel.MaxTitleLength ? value : value[..YouTubeChannel.MaxTitleLength];
    }

    private async Task<(int Status, JsonElement? Json)> SendJsonAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxJsonBytes)
                return (status, null);
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return (status, document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (0, null);
        }
    }
}
