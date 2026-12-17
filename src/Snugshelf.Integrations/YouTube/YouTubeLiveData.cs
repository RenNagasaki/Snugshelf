using Microsoft.AspNetCore.Http;

namespace Snugshelf.Integrations.YouTube;

/// <summary>Subscriptions with the time they were read from the Data API; <see cref="FetchedNow"/> = this call asked YouTube.</summary>
public sealed record YouTubeSubscriptionSnapshot(YouTubeSubscriptionList List, DateTimeOffset FetchedAt, bool FetchedNow);

/// <summary>An own playlist's playable entries in order; <see cref="Complete"/> false = cut at <see cref="YouTubeApi.MaxPlaylistEntryPages"/>.</summary>
public sealed record YouTubePlaylistEntries(IReadOnlyList<YouTubePlaylistEntry> Entries, bool Complete);

/// <summary>Video details by id and the ids YouTube answered nothing for (removed, private or never existed).</summary>
public sealed record YouTubeVideoLookup(IReadOnlyDictionary<string, YouTubeVideoInfo> Found, IReadOnlySet<string> Gone);

/// <summary>A cached channel feed; <see cref="Feed"/> null never gets stored.</summary>
public sealed record YouTubeCachedFeed(YouTubeFeed Feed, string? ETag, string? LastModified);

/// <summary>
/// Live YouTube data at request time (D164 (3)), held only in bounded memory caches: subscriptions and playlists 10
/// minutes per user, uploads playlists, uploads pages and video details 1 hour (2,000 entries each), channel feeds 30
/// minutes with conditional requests (5,000 channels, shared by all users). Nothing is written to the database. A 401
/// drops the cached access token and retries once.
/// </summary>
public sealed class YouTubeLiveData
{
    public static readonly TimeSpan SubscriptionsMaxAge = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan PlaylistsMaxAge = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan UploadsMaxAge = TimeSpan.FromHours(1);

    public static readonly TimeSpan VideosMaxAge = TimeSpan.FromHours(1);

    public static readonly TimeSpan FeedMaxAge = TimeSpan.FromMinutes(30);

    public const int MaxEntries = 2000;

    public const int MaxFeeds = 5000;

    public const int MaxUsers = 5000;

    private readonly YouTubeApi _api;
    private readonly YouTubeAccountService _accounts;
    private readonly YouTubeCache<Guid, YouTubeSubscriptionList> _subscriptions;
    private readonly YouTubeCache<Guid, YouTubePlaylistList> _playlists;
    private readonly YouTubeCache<(Guid User, string Playlist), YouTubePlaylistEntries> _playlistEntries;
    private readonly YouTubeCache<string, string> _uploadsPlaylists;
    private readonly YouTubeCache<(string Playlist, string Page), YouTubePlaylistPage> _uploadsPages;
    private readonly YouTubeCache<string, YouTubeVideoInfo?> _videos;
    private readonly YouTubeCache<string, YouTubeCachedFeed> _feeds;

    public YouTubeLiveData(YouTubeApi api, YouTubeAccountService accounts, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        _api = api;
        _accounts = accounts;
        _subscriptions = new(MaxUsers, time);
        _playlists = new(MaxEntries, time);
        _playlistEntries = new(MaxEntries, time);
        _uploadsPlaylists = new(MaxEntries, time);
        _uploadsPages = new(MaxEntries, time);
        _videos = new(MaxEntries, time);
        _feeds = new(MaxFeeds, time);
        accounts.LinkChanged += Forget;
    }

    /// <summary>The user's subscriptions, read again when the cached ones are <paramref name="maxAge"/> old.</summary>
    public async Task<YouTubeResult<YouTubeSubscriptionSnapshot>> SubscriptionsAsync(Guid userId, TimeSpan maxAge, CancellationToken cancellationToken)
    {
        if (_subscriptions.TryGet(userId, maxAge, out var cached, out var storedAt))
            return YouTubeResult<YouTubeSubscriptionSnapshot>.Ok(new YouTubeSubscriptionSnapshot(cached, storedAt, false));
        var fetched = await WithTokenAsync(userId, (token, ct) => _api.SubscriptionsAsync(token, ct), YouTubeErrors.NotLinked, cancellationToken)
            .ConfigureAwait(false);
        if (!fetched.IsOk)
            return fetched.As<YouTubeSubscriptionSnapshot>();
        _subscriptions.Set(userId, fetched.Value!);
        _subscriptions.TryGet(userId, TimeSpan.MaxValue, out _, out var at);
        return YouTubeResult<YouTubeSubscriptionSnapshot>.Ok(new YouTubeSubscriptionSnapshot(fetched.Value!, at, true));
    }

    /// <summary>Any cached subscriptions of the user regardless of age (the ticker keeps notifying on a quota stop).</summary>
    public YouTubeSubscriptionSnapshot? CachedSubscriptions(Guid userId) =>
        _subscriptions.TryGet(userId, TimeSpan.MaxValue, out var cached, out var at) ? new YouTubeSubscriptionSnapshot(cached, at, false) : null;

    public async Task<YouTubeResult<YouTubePlaylistList>> PlaylistsAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_playlists.TryGet(userId, PlaylistsMaxAge, out var cached))
            return YouTubeResult<YouTubePlaylistList>.Ok(cached);
        var fetched = await WithTokenAsync(userId, (token, ct) => _api.PlaylistsAsync(token, ct), YouTubeErrors.NotLinked, cancellationToken)
            .ConfigureAwait(false);
        if (fetched.IsOk)
            _playlists.Set(userId, fetched.Value!);
        return fetched;
    }

    /// <summary>The entries of a playlist, at most <see cref="YouTubeApi.MaxPlaylistEntryPages"/> pages; the caller checks ownership.</summary>
    public async Task<YouTubeResult<YouTubePlaylistEntries>> PlaylistEntriesAsync(Guid userId, string playlistId, CancellationToken cancellationToken)
    {
        if (_playlistEntries.TryGet((userId, playlistId), PlaylistsMaxAge, out var cached))
            return YouTubeResult<YouTubePlaylistEntries>.Ok(cached);
        var entries = new List<YouTubePlaylistEntry>();
        string? page = null;
        var complete = false;
        for (var n = 0; n < YouTubeApi.MaxPlaylistEntryPages; n++)
        {
            var token = page;
            var fetched = await WithTokenAsync(userId, (access, ct) => _api.PlaylistItemsAsync(access, playlistId, token, ct), YouTubeErrors.PlaylistNotFound,
                cancellationToken).ConfigureAwait(false);
            if (!fetched.IsOk)
                return fetched.As<YouTubePlaylistEntries>();
            entries.AddRange(fetched.Value!.Entries);
            page = fetched.Value.NextPageToken;
            if (page is null)
            {
                complete = true;
                break;
            }
        }
        var result = new YouTubePlaylistEntries(entries, complete);
        _playlistEntries.Set((userId, playlistId), result);
        return YouTubeResult<YouTubePlaylistEntries>.Ok(result);
    }

    /// <summary>One page of a channel's uploads (newest first by video publish time); <c>pageToken</c> null = the first.</summary>
    public async Task<YouTubeResult<YouTubePlaylistPage>> UploadsPageAsync(Guid userId, string channelId, string? pageToken, CancellationToken cancellationToken)
    {
        if (!_uploadsPlaylists.TryGet(channelId, UploadsMaxAge, out var playlist))
        {
            var lookup = await WithTokenAsync(userId, (token, ct) => _api.UploadsPlaylistsAsync(token, [channelId], ct), YouTubeErrors.NotSubscribed,
                cancellationToken).ConfigureAwait(false);
            if (!lookup.IsOk)
                return lookup.As<YouTubePlaylistPage>();
            if (!lookup.Value!.TryGetValue(channelId, out playlist!))
                return YouTubeResult<YouTubePlaylistPage>.Ok(new YouTubePlaylistPage([], null));
            _uploadsPlaylists.Set(channelId, playlist);
        }
        var key = (playlist, pageToken ?? "");
        if (_uploadsPages.TryGet(key, UploadsMaxAge, out var cached))
            return YouTubeResult<YouTubePlaylistPage>.Ok(cached);
        var fetched = await WithTokenAsync(userId, (token, ct) => _api.PlaylistItemsAsync(token, playlist, pageToken, ct), YouTubeErrors.NotSubscribed,
            cancellationToken).ConfigureAwait(false);
        if (fetched.Status == StatusCodes.Status404NotFound)
            return YouTubeResult<YouTubePlaylistPage>.Ok(new YouTubePlaylistPage([], null));
        if (!fetched.IsOk)
            return fetched;
        var page = fetched.Value! with
        {
            Entries = [.. fetched.Value!.Entries.OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.VideoId, StringComparer.Ordinal)],
        };
        _uploadsPages.Set(key, page);
        return YouTubeResult<YouTubePlaylistPage>.Ok(page);
    }

    /// <summary>Details of the videos through the cache or <c>videos.list</c> (batches of 50); an id YouTube answers nothing for is <see cref="YouTubeVideoLookup.Gone"/>.</summary>
    public async Task<YouTubeResult<YouTubeVideoLookup>> VideosAsync(Guid userId, IReadOnlyCollection<string> videoIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(videoIds);
        var found = new Dictionary<string, YouTubeVideoInfo>(StringComparer.Ordinal);
        var gone = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var id in videoIds.Distinct(StringComparer.Ordinal))
        {
            if (!_videos.TryGet(id, VideosMaxAge, out var info))
                missing.Add(id);
            else if (info is null)
                gone.Add(id);
            else
                found[id] = info;
        }
        if (missing.Count > 0)
        {
            var fetched = await WithTokenAsync(userId, (token, ct) => _api.VideosAsync(token, missing, ct), YouTubeErrors.VideoNotFound, cancellationToken)
                .ConfigureAwait(false);
            if (!fetched.IsOk)
                return fetched.As<YouTubeVideoLookup>();
            foreach (var id in missing)
            {
                var info = fetched.Value!.GetValueOrDefault(id);
                _videos.Set(id, info);
                if (info is null)
                    gone.Add(id);
                else
                    found[id] = info;
            }
        }
        return YouTubeResult<YouTubeVideoLookup>.Ok(new YouTubeVideoLookup(found, gone));
    }

    /// <summary>Details only from the cache (no request).</summary>
    public bool TryCachedVideo(string videoId, out YouTubeVideoInfo? info) => _videos.TryGet(videoId, VideosMaxAge, out info);

    /// <summary>
    /// A channel feed younger than <see cref="FeedMaxAge"/> from the cache; else, with <paramref name="fetch"/>, a
    /// conditional request (a failure returns the older copy, if any). <c>null</c> = no copy at all.
    /// </summary>
    public async Task<YouTubeCachedFeed?> FeedAsync(string channelId, bool fetch, CancellationToken cancellationToken)
    {
        if (_feeds.TryGet(channelId, FeedMaxAge, out var fresh))
            return fresh;
        var stale = _feeds.TryGet(channelId, TimeSpan.MaxValue, out var old) ? old : null;
        if (!fetch)
            return stale;
        var answer = await _api.FetchFeedAsync(channelId, stale?.ETag, stale?.LastModified, cancellationToken).ConfigureAwait(false);
        switch (answer.Status)
        {
            case YouTubeFeedStatus.Ok:
                var feed = new YouTubeCachedFeed(answer.Feed!, answer.ETag, answer.LastModified);
                _feeds.Set(channelId, feed);
                return feed;
            case YouTubeFeedStatus.NotModified when stale is not null:
                _feeds.Touch(channelId);
                return stale;
            default:
                return stale;
        }
    }

    /// <summary>Whether a feed copy younger than <see cref="FeedMaxAge"/> is cached.</summary>
    public bool HasFreshFeed(string channelId) => _feeds.TryGet(channelId, FeedMaxAge, out _);

    private void Forget(Guid userId)
    {
        _subscriptions.Remove(userId);
        _playlists.Remove(userId);
        _playlistEntries.RemoveWhere(k => k.User == userId);
    }

    private async Task<YouTubeResult<T>> WithTokenAsync<T>(Guid userId, Func<string, CancellationToken, Task<YouTubeCall<T>>> call, string notFoundCode,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var access = await _accounts.AccessAsync(userId, cancellationToken).ConfigureAwait(false);
            if (!access.IsOk)
                return access.As<T>();
            var result = await call(access.Value!.Token, cancellationToken).ConfigureAwait(false);
            switch (result.Status)
            {
                case YouTubeCallStatus.Ok:
                    return YouTubeResult<T>.Ok(result.Value!);
                case YouTubeCallStatus.Unauthorized when attempt == 0:
                    _accounts.DropToken(userId);
                    continue;
                case YouTubeCallStatus.QuotaExceeded:
                    return YouTubeResult<T>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.QuotaExceeded,
                        "The daily YouTube Data API quota of this server is used up; it resets at midnight Pacific time.");
                case YouTubeCallStatus.NotFound:
                    return YouTubeResult<T>.Fail(StatusCodes.Status404NotFound, notFoundCode, "YouTube does not know it.");
                default:
                    return YouTubeResult<T>.Fail(StatusCodes.Status502BadGateway, YouTubeErrors.Unreachable, "YouTube did not answer.");
            }
        }
    }
}
