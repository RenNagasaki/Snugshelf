namespace Snugshelf.Addons.YouTube;

/// <summary>An answer of the Data API and the link whose access token asked for it.</summary>
internal sealed record YouTubeLinked<T>(Guid LinkId, T Value);

/// <summary>
/// The subscriptions of the link <see cref="LinkId"/>, asked for at <see cref="RequestedAt"/> (before the first request, so
/// what the user changed later may be missing); <see cref="FetchedNow"/> false = from memory.
/// </summary>
internal sealed record YouTubeSubscriptionSnapshot(Guid LinkId, YouTubeSubscriptionList List, DateTimeOffset RequestedAt, bool FetchedNow);

/// <summary>An own playlist's playable entries in order; <see cref="Complete"/> false = cut at <see cref="YouTubeApi.MaxPlaylistEntryPages"/>.</summary>
internal sealed record YouTubePlaylistEntries(IReadOnlyList<YouTubePlaylistEntry> Entries, bool Complete);

/// <summary>Video details by id and the ids YouTube answered nothing for (removed, private or never existed).</summary>
internal sealed record YouTubeVideoLookup(IReadOnlyDictionary<string, YouTubeVideoInfo> Found, IReadOnlySet<string> Gone);

internal sealed record YouTubeCachedFeed(YouTubeFeed Feed, string? ETag, string? LastModified);

/// <summary>
/// Live YouTube data at request time (D164 (3)), held only in bounded memory caches: subscriptions and playlists 10
/// minutes per user, uploads playlists, uploads pages and video details 1 hour, channel feeds 30 minutes with conditional
/// requests, shared by all users. Callers that want the same share one load (<see cref="YouTubeLoads"/>), so a cancelled
/// caller ends only its own wait. A changed link drops what the old one loaded. Never call it inside a transaction.
/// </summary>
internal sealed class YouTubeLiveData
{
    public static readonly TimeSpan SubscriptionsMaxAge = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan PlaylistsMaxAge = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan UploadsMaxAge = TimeSpan.FromHours(1);

    public static readonly TimeSpan VideosMaxAge = TimeSpan.FromHours(1);

    public static readonly TimeSpan FeedMaxAge = TimeSpan.FromMinutes(30);

    public const int MaxEntries = 2000;

    public const int MaxFeeds = 5000;

    public const int MaxUsers = 5000;

    private static readonly YouTubePlaylistPage EmptyPage = new([], null);

    private readonly YouTubeApi _api;
    private readonly YouTubeAccountService _accounts;
    private readonly TimeProvider _time;
    private readonly YouTubeLoads _loads = new();
    private readonly YouTubeCache<Guid, YouTubeSubscriptionSnapshot> _subscriptions;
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
        _time = time;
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
    public Task<YouTubeResult<YouTubeSubscriptionSnapshot>> SubscriptionsAsync(Guid userId, TimeSpan maxAge, CancellationToken cancellationToken) =>
        _loads.GetAsync(userId, "subscriptions", "",
            () => _subscriptions.TryGet(userId, maxAge, out var known) ? known with { FetchedNow = false } : null,
            async () =>
            {
                var requestedAt = _time.GetUtcNow();
                var fetched = await CallAsync(userId, _api.SubscriptionsAsync, YouTubeErrors.NotLinked, CancellationToken.None).ConfigureAwait(false);
                return fetched.Value is { } answer
                    ? YouTubeResult<YouTubeSubscriptionSnapshot>.Ok(new YouTubeSubscriptionSnapshot(answer.LinkId, answer.Value, requestedAt, true))
                    : fetched.As<YouTubeSubscriptionSnapshot>();
            },
            snapshot => _subscriptions.Set(userId, snapshot), cancellationToken);

    /// <summary>Any cached subscriptions of the user regardless of age (the feed job keeps notifying on a quota stop).</summary>
    public YouTubeSubscriptionSnapshot? CachedSubscriptions(Guid userId) =>
        _subscriptions.TryGet(userId, TimeSpan.MaxValue, out var known) ? known with { FetchedNow = false } : null;

    public Task<YouTubeResult<YouTubePlaylistList>> PlaylistsAsync(Guid userId, CancellationToken cancellationToken) =>
        _loads.GetAsync(userId, "playlists", "",
            () => _playlists.TryGet(userId, PlaylistsMaxAge, out var known) ? known : null,
            async () => Unlinked(await CallAsync(userId, _api.PlaylistsAsync, YouTubeErrors.NotLinked, CancellationToken.None).ConfigureAwait(false)),
            playlists => _playlists.Set(userId, playlists), cancellationToken);

    /// <summary>The entries of a playlist, at most <see cref="YouTubeApi.MaxPlaylistEntryPages"/> pages; the caller checks ownership.</summary>
    public Task<YouTubeResult<YouTubePlaylistEntries>> PlaylistEntriesAsync(Guid userId, string playlistId, CancellationToken cancellationToken) =>
        _loads.GetAsync(userId, "playlist-entries", playlistId,
            () => _playlistEntries.TryGet((userId, playlistId), PlaylistsMaxAge, out var known) ? known : null,
            () => LoadEntriesAsync(userId, playlistId),
            entries => _playlistEntries.Set((userId, playlistId), entries), cancellationToken);

    /// <summary>One page of a channel's uploads (newest first by video publish time); <paramref name="pageToken"/> null = the first.</summary>
    public async Task<YouTubeResult<YouTubePlaylistPage>> UploadsPageAsync(Guid userId, string channelId, string? pageToken, CancellationToken cancellationToken)
    {
        var lookup = await UploadsPlaylistAsync(userId, channelId, cancellationToken).ConfigureAwait(false);
        if (lookup.Value is not { } playlist)
            return lookup.Status == 404 ? YouTubeResult<YouTubePlaylistPage>.Ok(EmptyPage) : lookup.As<YouTubePlaylistPage>();
        var key = (playlist, pageToken ?? "");
        var page = await _loads.GetAsync(userId, "uploads", $"{playlist} {pageToken}",
            () => _uploadsPages.TryGet(key, UploadsMaxAge, out var known) ? known : null,
            async () => NewestFirst(Unlinked(await CallAsync(userId, (token, stop) => _api.PlaylistItemsAsync(token, playlist, pageToken, stop),
                YouTubeErrors.NotSubscribed, CancellationToken.None).ConfigureAwait(false))),
            loaded => _uploadsPages.Set(key, loaded), cancellationToken).ConfigureAwait(false);
        return page.Status == 404 ? YouTubeResult<YouTubePlaylistPage>.Ok(EmptyPage) : page;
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
            if (_videos.TryGet(id, VideosMaxAge, out var known))
                Add(id, known);
            else
                missing.Add(id);
        }
        if (missing.Count > 0)
        {
            missing.Sort(StringComparer.Ordinal);
            var fetched = await _loads.GetAsync(userId, "videos", string.Join(',', missing), () => null,
                async () => Unlinked(await CallAsync(userId, (token, stop) => _api.VideosAsync(token, missing, stop), YouTubeErrors.VideoNotFound,
                    CancellationToken.None).ConfigureAwait(false)),
                loaded => missing.ForEach(id => _videos.Set(id, loaded.GetValueOrDefault(id))), cancellationToken).ConfigureAwait(false);
            if (!fetched.IsOk)
                return fetched.As<YouTubeVideoLookup>();
            missing.ForEach(id => Add(id, fetched.Value!.GetValueOrDefault(id)));
        }
        return YouTubeResult<YouTubeVideoLookup>.Ok(new YouTubeVideoLookup(found, gone));

        void Add(string id, YouTubeVideoInfo? info)
        {
            if (info is null)
                gone.Add(id);
            else
                found[id] = info;
        }
    }

    /// <summary>The copy of a channel feed in memory, however old, and whether it is younger than <see cref="FeedMaxAge"/>; no request.</summary>
    public (YouTubeCachedFeed? Feed, bool IsFresh) CachedFeed(string channelId)
    {
        if (_feeds.TryGet(channelId, FeedMaxAge, out var fresh))
            return (fresh, true);
        return (_feeds.TryGet(channelId, TimeSpan.MaxValue, out var old) ? old : null, false);
    }

    /// <summary>
    /// A channel feed younger than <see cref="FeedMaxAge"/> from the cache, else by a conditional request; when that fails the
    /// older copy. <c>null</c> = no copy at all.
    /// </summary>
    public async Task<YouTubeCachedFeed?> FeedAsync(string channelId, CancellationToken cancellationToken)
    {
        var loaded = await _loads.GetAsync(Guid.Empty, "feed", channelId,
            () => CachedFeed(channelId) is { IsFresh: true } known ? known.Feed : null,
            () => LoadFeedAsync(channelId),
            feed => _feeds.Set(channelId, feed), cancellationToken).ConfigureAwait(false);
        return loaded.Value ?? CachedFeed(channelId).Feed;
    }

    /// <summary>
    /// One Data API call with the user's access token, outside the caches: a 401 drops the token and asks once more. 409
    /// <c>youtube.quota_exceeded</c>, 404 <paramref name="notFoundCode"/>, 502 <c>youtube.unreachable</c> or the failure of
    /// <see cref="YouTubeAccountService.AccessAsync"/>.
    /// </summary>
    public async Task<YouTubeResult<YouTubeLinked<T>>> CallAsync<T>(Guid userId, Func<string, CancellationToken, Task<YouTubeCall<T>>> call, string notFoundCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        for (var attempt = 0; ; attempt++)
        {
            var access = await _accounts.AccessAsync(userId, cancellationToken).ConfigureAwait(false);
            if (access.Value is not { } granted)
                return access.As<YouTubeLinked<T>>();
            var result = await call(granted.Token, cancellationToken).ConfigureAwait(false);
            switch (result.Status)
            {
                case YouTubeCallStatus.Ok:
                    return YouTubeResult<YouTubeLinked<T>>.Ok(new YouTubeLinked<T>(granted.LinkId, result.Value!));
                case YouTubeCallStatus.Unauthorized when attempt == 0:
                    _accounts.Reject(granted);
                    continue;
                case YouTubeCallStatus.QuotaExceeded:
                    return YouTubeResult<YouTubeLinked<T>>.Fail(409, YouTubeErrors.QuotaExceeded);
                case YouTubeCallStatus.NotFound:
                    return YouTubeResult<YouTubeLinked<T>>.Fail(404, notFoundCode);
                default:
                    return YouTubeResult<YouTubeLinked<T>>.Fail(502, YouTubeErrors.Unreachable);
            }
        }
    }

    private void Forget(Guid userId) => _loads.Forget(userId, () =>
    {
        _subscriptions.Remove(userId);
        _playlists.Remove(userId);
        _playlistEntries.RemoveWhere(k => k.User == userId);
    });

    private async Task<YouTubeResult<YouTubePlaylistEntries>> LoadEntriesAsync(Guid userId, string playlistId)
    {
        var entries = new List<YouTubePlaylistEntry>();
        string? page = null;
        for (var n = 0; n < YouTubeApi.MaxPlaylistEntryPages; n++)
        {
            var pageToken = page;
            var fetched = await CallAsync(userId, (token, stop) => _api.PlaylistItemsAsync(token, playlistId, pageToken, stop), YouTubeErrors.PlaylistNotFound,
                CancellationToken.None).ConfigureAwait(false);
            if (fetched.Value is not { Value: var loaded })
                return fetched.As<YouTubePlaylistEntries>();
            entries.AddRange(loaded.Entries);
            page = loaded.NextPageToken;
            if (page is null)
                return YouTubeResult<YouTubePlaylistEntries>.Ok(new YouTubePlaylistEntries(entries, true));
        }
        return YouTubeResult<YouTubePlaylistEntries>.Ok(new YouTubePlaylistEntries(entries, false));
    }

    /// <summary>The uploads playlist of a channel, 404 when YouTube names none.</summary>
    private Task<YouTubeResult<string>> UploadsPlaylistAsync(Guid userId, string channelId, CancellationToken cancellationToken) =>
        _loads.GetAsync(userId, "uploads-playlist", channelId,
            () => _uploadsPlaylists.TryGet(channelId, UploadsMaxAge, out var known) ? known : null,
            async () =>
            {
                var fetched = await CallAsync(userId, (token, stop) => _api.UploadsPlaylistsAsync(token, [channelId], stop), YouTubeErrors.NotSubscribed,
                    CancellationToken.None).ConfigureAwait(false);
                if (fetched.Value is not { Value: var playlists })
                    return fetched.As<string>();
                return playlists.TryGetValue(channelId, out var playlist)
                    ? YouTubeResult<string>.Ok(playlist)
                    : YouTubeResult<string>.Fail(404, YouTubeErrors.NotSubscribed);
            },
            playlist => _uploadsPlaylists.Set(channelId, playlist), cancellationToken);

    private async Task<YouTubeResult<YouTubeCachedFeed>> LoadFeedAsync(string channelId)
    {
        var stale = CachedFeed(channelId).Feed;
        var answer = await _api.FetchFeedAsync(channelId, stale?.ETag, stale?.LastModified, CancellationToken.None).ConfigureAwait(false);
        return answer.Status switch
        {
            YouTubeFeedStatus.Ok => YouTubeResult<YouTubeCachedFeed>.Ok(new YouTubeCachedFeed(answer.Feed!, answer.ETag, answer.LastModified)),
            YouTubeFeedStatus.NotModified when stale is not null => YouTubeResult<YouTubeCachedFeed>.Ok(stale),
            _ => YouTubeResult<YouTubeCachedFeed>.Fail(502, YouTubeErrors.Unreachable),
        };
    }

    private static YouTubeResult<T> Unlinked<T>(YouTubeResult<YouTubeLinked<T>> result) =>
        result.Value is { } answer ? YouTubeResult<T>.Ok(answer.Value) : result.As<T>();

    private static YouTubeResult<YouTubePlaylistPage> NewestFirst(YouTubeResult<YouTubePlaylistPage> result) =>
        result.Value is { } page
            ? YouTubeResult<YouTubePlaylistPage>.Ok(page with
            {
                Entries = [.. page.Entries.OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.VideoId, StringComparer.Ordinal)],
            })
            : result;
}
