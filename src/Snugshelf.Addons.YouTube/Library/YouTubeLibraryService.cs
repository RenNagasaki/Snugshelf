using System.Collections.Concurrent;
using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The per-user side of a YouTube library (D164): the caller's linked account, live through <see cref="YouTubeLiveData"/>.
/// Every call checks that the viewer sees the library (else 404 <c>library.not_found</c>); calls that need YouTube data need
/// an active link (409 <c>youtube.not_linked</c>, <c>youtube.needs_relink</c>). Results of <see cref="SetBellAsync"/> and
/// <see cref="SetStateAsync"/> are answered through <see cref="YouTubeLinkedWrites.Answer"/>.
/// </summary>
internal sealed class YouTubeLibraryService(
    ILibraryQuery libraries,
    YouTubeLiveData live,
    YouTubeAccountService accounts,
    YouTubeLinkStore links,
    YouTubeMuteStore mutes,
    YouTubeLinkedWrites writes,
    IAddonFeedStates states)
{
    public const int DefaultLimit = 30;

    public const int MaxLimit = 100;

    /// <summary>Feeds a feed request reads inline when they are missing or old.</summary>
    public const int InlineFeedFetches = 20;

    /// <summary>Uploads pages <c>next</c> reads after the page with the current video.</summary>
    public const int NextExtraPages = 2;

    /// <summary>Uploads pages <c>next</c> searches for the current video.</summary>
    public const int NextSearchPages = 20;

    private const int Parallelism = 4;

    public async Task<YouTubeResult<YouTubeLibraryView>> LibraryAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is not { } name)
            return LibraryMissing<YouTubeLibraryView>();
        var account = await accounts.GetAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeLibraryView>.Ok(new YouTubeLibraryView(libraryId, name, account.LinkAvailable, account.State, account.Reason, account.ChannelTitle));
    }

    public async Task<YouTubeResult<YouTubeSubscriptionPage>> SubscriptionsAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeSubscriptionPage>();
        var subscriptions = await live.SubscriptionsAsync(viewer.UserId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsOk)
            return subscriptions.As<YouTubeSubscriptionPage>();
        var muted = await mutes.GetAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        var list = subscriptions.Value!.List;
        return YouTubeResult<YouTubeSubscriptionPage>.Ok(new YouTubeSubscriptionPage(
            [.. list.Items.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.ChannelId, StringComparer.Ordinal)
                .Select(s => new YouTubeSubscriptionView(s.ChannelId, s.Title, s.ThumbUrl, !muted.Contains(s.ChannelId)))],
            !list.Complete));
    }

    /// <summary>Switches the bell of a subscribed channel; 404 <c>youtube.not_subscribed</c> for any other channel.</summary>
    public async Task<YouTubeResult<YouTubeSubscriptionView>> SetBellAsync(AddonViewer viewer, Guid libraryId, string channelId, YouTubeBellInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null)
            return YouTubeResult<YouTubeSubscriptionView>.Fail(400, YouTubeErrors.StateInvalid, "bell");
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeSubscriptionView>();
        var subscription = await SubscriptionAsync(viewer.UserId, channelId, cancellationToken).ConfigureAwait(false);
        if (subscription.Value is not { Value: var channel } linked)
            return subscription.As<YouTubeSubscriptionView>();
        var outcome = await mutes.SetAsync(viewer.UserId, linked.LinkId, channelId, !input.On, cancellationToken).ConfigureAwait(false);
        return outcome == YouTubeWrite.Done
            ? YouTubeResult<YouTubeSubscriptionView>.Ok(new YouTubeSubscriptionView(channel.ChannelId, channel.Title, channel.ThumbUrl, input.On))
            : YouTubeLinkedWrites.Failure<YouTubeSubscriptionView>(outcome);
    }

    /// <summary>New videos of every subscription from the channel feeds; <c>before</c> = <c>nextBefore</c> of the previous page.</summary>
    public async Task<YouTubeResult<YouTubeFeedPage>> FeedAsync(AddonViewer viewer, Guid libraryId, string? before, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (limit is < 1 or > MaxLimit)
            return YouTubeResult<YouTubeFeedPage>.Fail(400, YouTubeErrors.CursorInvalid, "limit", ("max", MaxLimit));
        YouTubeFeedCursor? cursor = null;
        if (before is { Length: > 0 })
        {
            cursor = YouTubeFeedCursor.Decode(before);
            if (cursor is null)
                return YouTubeResult<YouTubeFeedPage>.Fail(400, YouTubeErrors.CursorInvalid);
        }
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeFeedPage>();
        var feed = await FeedEntriesAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        if (!feed.IsOk)
            return feed.As<YouTubeFeedPage>();
        var (entries, partial) = feed.Value!;
        IEnumerable<FeedVideo> rest = entries;
        if (cursor is { } c)
            rest = rest.Where(e => e.PublishedAt < c.At || (e.PublishedAt == c.At && string.CompareOrdinal(e.VideoId, c.VideoId) < 0));
        var page = rest.Take(limit + 1).ToList();
        string? next = null;
        if (page.Count > limit)
        {
            page.RemoveAt(limit);
            next = new YouTubeFeedCursor(page[^1].PublishedAt, page[^1].VideoId).Encode();
        }
        var known = await StatesAsync(viewer.UserId, page.Select(p => p.VideoId), cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeFeedPage>.Ok(new YouTubeFeedPage([.. page.Select(p => View(p, known))], next, partial));
    }

    /// <summary>One page (50) of a subscribed channel's uploads, newest first; 404 <c>youtube.not_subscribed</c>.</summary>
    public async Task<YouTubeResult<YouTubeChannelUploads>> UploadsAsync(AddonViewer viewer, Guid libraryId, string channelId, string? page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeChannelUploads>();
        var subscription = await SubscriptionAsync(viewer.UserId, channelId, cancellationToken).ConfigureAwait(false);
        if (subscription.Value is not { Value: var channel })
            return subscription.As<YouTubeChannelUploads>();
        var uploads = await live.UploadsPageAsync(viewer.UserId, channelId, page is { Length: > 0 } ? page : null, cancellationToken).ConfigureAwait(false);
        if (uploads.Value is not { } loaded)
            return uploads.As<YouTubeChannelUploads>();
        var known = await StatesAsync(viewer.UserId, loaded.Entries.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
        var muted = await mutes.GetAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeChannelUploads>.Ok(new YouTubeChannelUploads(channel.ChannelId, channel.Title, channel.ThumbUrl,
            !muted.Contains(channelId), [.. loaded.Entries.Select(e => View(Of(e, channel), known))], loaded.NextPageToken));
    }

    public async Task<YouTubeResult<YouTubePlaylistSummaryPage>> PlaylistsAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubePlaylistSummaryPage>();
        var playlists = await live.PlaylistsAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        if (playlists.Value is not { } list)
            return playlists.As<YouTubePlaylistSummaryPage>();
        return YouTubeResult<YouTubePlaylistSummaryPage>.Ok(new YouTubePlaylistSummaryPage(
            [.. list.Items.Select(p => new YouTubePlaylistSummary(p.PlaylistId, p.Title, p.ThumbUrl, p.ItemCount))], !list.Complete));
    }

    /// <summary>An own playlist with its entries; 404 <c>youtube.playlist_not_found</c> for any other playlist.</summary>
    public async Task<YouTubeResult<YouTubePlaylistDetail>> PlaylistAsync(AddonViewer viewer, Guid libraryId, string playlistId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubePlaylistDetail>();
        var owned = await OwnPlaylistAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
        if (owned.Value is not { } playlist)
            return owned.As<YouTubePlaylistDetail>();
        var entries = await live.PlaylistEntriesAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
        if (entries.Value is not { } loaded)
            return entries.As<YouTubePlaylistDetail>();
        var known = await StatesAsync(viewer.UserId, loaded.Entries.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubePlaylistDetail>.Ok(new YouTubePlaylistDetail(playlistId, playlist.Title,
            [.. loaded.Entries.Select((e, i) => View(Of(e, null), known) with { Position = i })], !loaded.Complete));
    }

    /// <summary>
    /// One video: of a subscribed channel, or with <paramref name="from"/> <c>playlist:&lt;id&gt;</c> an entry of that own
    /// playlist (<paramref name="position"/> picks the entry when the video is in it more than once). 404 <c>youtube.video_not_found</c>.
    /// </summary>
    public async Task<YouTubeResult<YouTubeVideoView>> VideoAsync(AddonViewer viewer, Guid libraryId, string videoId, string? from, int? position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoView>();
        if (!YouTubeIds.IsVideoId(videoId))
            return VideoMissing<YouTubeVideoView>();
        var source = from is null ? null : YouTubeSource.Parse(from);
        if (from is not null && source is null)
            return SourceInvalid<YouTubeVideoView>();
        var details = await live.VideosAsync(viewer.UserId, [videoId], cancellationToken).ConfigureAwait(false);
        if (!details.IsOk)
            return details.As<YouTubeVideoView>();
        if (!details.Value!.Found.TryGetValue(videoId, out var info))
            return VideoMissing<YouTubeVideoView>();
        int? at = null;
        if (source is { Kind: YouTubeSource.Playlist, Id: { } playlistId })
        {
            var entries = await PlaylistEntriesAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
            if (entries.IsOk)
                at = IndexIn(entries.Value!, videoId, position);
        }
        if (at is null)
        {
            var subscription = await SubscriptionAsync(viewer.UserId, info.ChannelId, cancellationToken).ConfigureAwait(false);
            if (!subscription.IsOk)
                return subscription.Code == YouTubeErrors.NotSubscribed ? VideoMissing<YouTubeVideoView>() : subscription.As<YouTubeVideoView>();
        }
        var known = await StatesAsync(viewer.UserId, [videoId], cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeVideoView>.Ok(View(Of(info), known) with { Position = at });
    }

    /// <summary>
    /// Sets watched (now or cleared) and the position without asking YouTube; any stored link will do, also one that needs a
    /// relink. The write belongs to the link found here: replaced or gone meanwhile, nothing is written.
    /// </summary>
    public async Task<YouTubeResult<YouTubeVideoStateView>> SetStateAsync(AddonViewer viewer, Guid libraryId, string videoId, YouTubeVideoStateInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null || (input.Watched is null && input.PositionSeconds is null) || input.PositionSeconds is < 0 or > IAddonFeedStates.MaxPositionSeconds)
            return YouTubeResult<YouTubeVideoStateView>.Fail(400, YouTubeErrors.StateInvalid, "position", ("max", IAddonFeedStates.MaxPositionSeconds));
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoStateView>();
        if (!YouTubeIds.IsVideoId(videoId))
            return VideoMissing<YouTubeVideoStateView>();
        if (await links.GetAsync(viewer.UserId, cancellationToken).ConfigureAwait(false) is not { } link)
            return YouTubeResult<YouTubeVideoStateView>.Fail(409, YouTubeErrors.NotLinked);
        AddonFeedState? state = null;
        var outcome = await writes.RunAsync(viewer.UserId, link.Id, async (transaction, stop) =>
        {
            state = await transaction.FeedStates.SetAsync(viewer.UserId, videoId, input.Watched, input.PositionSeconds, stop).ConfigureAwait(false);
            return state is null ? YouTubeWrite.Refused : YouTubeWrite.Done;
        }, cancellationToken).ConfigureAwait(false);
        return outcome == YouTubeWrite.Done
            ? YouTubeResult<YouTubeVideoStateView>.Ok(new YouTubeVideoStateView(videoId, state!.WatchedAt is not null, state.PositionSeconds))
            : YouTubeLinkedWrites.Failure<YouTubeVideoStateView>(outcome);
    }

    /// <summary>
    /// The video after <paramref name="videoId"/> in its source (D164 (6)): feed and channel the next older one not watched
    /// (a channel reads at most <see cref="NextExtraPages"/> more uploads pages), a playlist the next position.
    /// <c>Ok(null)</c> = end of the list or the current video is not in it; 404 <c>youtube.source_not_found</c> for a
    /// channel not subscribed or a playlist not owned.
    /// </summary>
    public async Task<YouTubeResult<YouTubeVideoView?>> NextAsync(AddonViewer viewer, Guid libraryId, string videoId, string? from, int? position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoView?>();
        return YouTubeSource.Parse(from) switch
        {
            null => SourceInvalid<YouTubeVideoView?>(),
            { Kind: YouTubeSource.Feed } => await NextInFeedAsync(viewer.UserId, videoId, cancellationToken).ConfigureAwait(false),
            { Kind: YouTubeSource.Channel, Id: { } channelId } => await NextInChannelAsync(viewer.UserId, videoId, channelId, cancellationToken).ConfigureAwait(false),
            { Id: var playlistId } => await NextInPlaylistAsync(viewer.UserId, videoId, playlistId!, position, cancellationToken).ConfigureAwait(false),
        };
    }

    private sealed record FeedVideo(string VideoId, string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt);

    private sealed record FeedEntries(List<FeedVideo> Entries, bool Partial);

    private async Task<YouTubeResult<YouTubeVideoView?>> NextInFeedAsync(Guid userId, string videoId, CancellationToken cancellationToken)
    {
        var feed = await FeedEntriesAsync(userId, cancellationToken).ConfigureAwait(false);
        if (!feed.IsOk)
            return feed.As<YouTubeVideoView?>();
        var index = feed.Value!.Entries.FindIndex(e => e.VideoId == videoId);
        return YouTubeResult<YouTubeVideoView?>.Ok(index < 0
            ? null
            : await FirstUnwatchedAsync(userId, feed.Value.Entries[(index + 1)..], cancellationToken).ConfigureAwait(false));
    }

    private async Task<YouTubeResult<YouTubeVideoView?>> NextInChannelAsync(Guid userId, string videoId, string channelId, CancellationToken cancellationToken)
    {
        var subscription = await SubscriptionAsync(userId, channelId, cancellationToken).ConfigureAwait(false);
        if (subscription.Code == YouTubeErrors.NotSubscribed)
            return SourceMissing<YouTubeVideoView?>();
        if (subscription.Value is not { Value: var channel })
            return subscription.As<YouTubeVideoView?>();
        string? page = null;
        int? foundOn = null;
        for (var n = 0; n < NextSearchPages && (foundOn is null || n <= foundOn + NextExtraPages); n++)
        {
            var uploads = await live.UploadsPageAsync(userId, channelId, page, cancellationToken).ConfigureAwait(false);
            if (uploads.Value is not { } loaded)
                return uploads.As<YouTubeVideoView?>();
            var candidates = loaded.Entries.Select(e => Of(e, channel)).ToList();
            if (foundOn is null)
            {
                var index = candidates.FindIndex(e => e.VideoId == videoId);
                if (index >= 0)
                {
                    foundOn = n;
                    candidates.RemoveRange(0, index + 1);
                }
            }
            if (foundOn is not null && await FirstUnwatchedAsync(userId, candidates, cancellationToken).ConfigureAwait(false) is { } next)
                return YouTubeResult<YouTubeVideoView?>.Ok(next);
            page = loaded.NextPageToken;
            if (page is null)
                break;
        }
        return YouTubeResult<YouTubeVideoView?>.Ok(null);
    }

    private async Task<YouTubeResult<YouTubeVideoView?>> NextInPlaylistAsync(Guid userId, string videoId, string playlistId, int? position,
        CancellationToken cancellationToken)
    {
        var entries = await PlaylistEntriesAsync(userId, playlistId, cancellationToken).ConfigureAwait(false);
        if (entries.Value is not { } loaded)
            return entries.As<YouTubeVideoView?>();
        if (IndexIn(loaded, videoId, position) is not { } index || index + 1 >= loaded.Entries.Count)
            return YouTubeResult<YouTubeVideoView?>.Ok(null);
        var next = loaded.Entries[index + 1];
        var known = await StatesAsync(userId, [next.VideoId], cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeVideoView?>.Ok(View(Of(next, null), known) with { Position = index + 1 });
    }

    private async Task<YouTubeVideoView?> FirstUnwatchedAsync(Guid userId, List<FeedVideo> videos, CancellationToken cancellationToken)
    {
        var known = await StatesAsync(userId, videos.Select(v => v.VideoId), cancellationToken).ConfigureAwait(false);
        return videos.Find(v => known.GetValueOrDefault(v.VideoId)?.WatchedAt is null) is { } next ? View(next, known) : null;
    }

    /// <summary>Every entry of the subscribed channels' feeds, newest first (ties by video id), deduplicated.</summary>
    private async Task<YouTubeResult<FeedEntries>> FeedEntriesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var subscriptions = await live.SubscriptionsAsync(userId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsOk)
            return subscriptions.As<FeedEntries>();
        var channels = subscriptions.Value!.List.Items;
        var feeds = new ConcurrentDictionary<string, YouTubeFeed>(StringComparer.Ordinal);
        var refresh = new List<YouTubeSubscription>();
        foreach (var channel in channels)
        {
            var (cached, isFresh) = live.CachedFeed(channel.ChannelId);
            if (cached is not null)
                feeds[channel.ChannelId] = cached.Feed;
            if (!isFresh)
                refresh.Add(channel);
        }
        var inline = refresh.OrderBy(c => feeds.ContainsKey(c.ChannelId)).Take(InlineFeedFetches).ToList();
        await Parallel.ForEachAsync(inline, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken }, async (channel, stop) =>
        {
            if (await live.FeedAsync(channel.ChannelId, stop).ConfigureAwait(false) is { } fetched)
                feeds[channel.ChannelId] = fetched.Feed;
        }).ConfigureAwait(false);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = channels
            .Where(c => feeds.ContainsKey(c.ChannelId))
            .SelectMany(c => feeds[c.ChannelId].Entries.Select(e => new FeedVideo(e.VideoId, e.Title, c.ChannelId, c.Title, e.PublishedAt)))
            .OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.VideoId, StringComparer.Ordinal)
            .Where(e => seen.Add(e.VideoId))
            .ToList();
        return YouTubeResult<FeedEntries>.Ok(new FeedEntries(entries, channels.Any(c => !feeds.ContainsKey(c.ChannelId))));
    }

    private async Task<YouTubeResult<YouTubeLinked<YouTubeSubscription>>> SubscriptionAsync(Guid userId, string channelId, CancellationToken cancellationToken)
    {
        var subscriptions = await live.SubscriptionsAsync(userId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (subscriptions.Value is not { } snapshot)
            return subscriptions.As<YouTubeLinked<YouTubeSubscription>>();
        return snapshot.List.Items.FirstOrDefault(s => s.ChannelId == channelId) is { } found
            ? YouTubeResult<YouTubeLinked<YouTubeSubscription>>.Ok(new YouTubeLinked<YouTubeSubscription>(snapshot.LinkId, found))
            : YouTubeResult<YouTubeLinked<YouTubeSubscription>>.Fail(404, YouTubeErrors.NotSubscribed);
    }

    private async Task<YouTubeResult<YouTubePlaylistInfo>> OwnPlaylistAsync(Guid userId, string playlistId, CancellationToken cancellationToken)
    {
        var playlists = await live.PlaylistsAsync(userId, cancellationToken).ConfigureAwait(false);
        if (playlists.Value is not { } list)
            return playlists.As<YouTubePlaylistInfo>();
        return list.Items.FirstOrDefault(p => p.PlaylistId == playlistId) is { } found
            ? YouTubeResult<YouTubePlaylistInfo>.Ok(found)
            : YouTubeResult<YouTubePlaylistInfo>.Fail(404, YouTubeErrors.PlaylistNotFound);
    }

    /// <summary>Entries of an own playlist; a foreign playlist is 404 <c>youtube.source_not_found</c>.</summary>
    private async Task<YouTubeResult<YouTubePlaylistEntries>> PlaylistEntriesAsync(Guid userId, string playlistId, CancellationToken cancellationToken)
    {
        var owned = await OwnPlaylistAsync(userId, playlistId, cancellationToken).ConfigureAwait(false);
        if (owned.Code == YouTubeErrors.PlaylistNotFound)
            return SourceMissing<YouTubePlaylistEntries>();
        if (!owned.IsOk)
            return owned.As<YouTubePlaylistEntries>();
        return await live.PlaylistEntriesAsync(userId, playlistId, cancellationToken).ConfigureAwait(false);
    }

    private static int? IndexIn(YouTubePlaylistEntries entries, string videoId, int? position)
    {
        if (position is { } at && at >= 0 && at < entries.Entries.Count && entries.Entries[at].VideoId == videoId)
            return at;
        var index = entries.Entries.ToList().FindIndex(e => e.VideoId == videoId);
        return index < 0 ? null : index;
    }

    private async Task<Dictionary<string, AddonFeedState>> StatesAsync(Guid userId, IEnumerable<string> videoIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, AddonFeedState>(StringComparer.Ordinal);
        foreach (var chunk in videoIds.Distinct(StringComparer.Ordinal).Chunk(IAddonFeedStates.MaxPageSize))
        {
            foreach (var state in await states.GetAsync(userId, chunk, cancellationToken).ConfigureAwait(false))
                result[state.ExternalId] = state;
        }
        return result;
    }

    private static FeedVideo Of(YouTubePlaylistEntry entry, YouTubeSubscription? channel) =>
        new(entry.VideoId, entry.Title, channel?.ChannelId ?? entry.ChannelId ?? "", channel?.Title ?? entry.ChannelTitle ?? "", entry.PublishedAt);

    private static FeedVideo Of(YouTubeVideoInfo info) => new(info.VideoId, info.Title, info.ChannelId, info.ChannelTitle, info.PublishedAt);

    private static YouTubeVideoView View(FeedVideo video, Dictionary<string, AddonFeedState> known)
    {
        var state = known.GetValueOrDefault(video.VideoId);
        return new YouTubeVideoView(video.VideoId, video.Title, video.ChannelId, video.ChannelTitle, video.PublishedAt, YouTubeApi.ThumbnailUrl(video.VideoId),
            state?.WatchedAt is not null, state?.PositionSeconds);
    }

    private async Task<string?> NameAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken) =>
        await libraries.GetAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is { Type: YouTubeNames.LibraryType } library ? library.Name : null;

    private static YouTubeResult<T> LibraryMissing<T>() => YouTubeResult<T>.Fail(404, YouTubeErrors.LibraryNotFound);

    private static YouTubeResult<T> VideoMissing<T>() => YouTubeResult<T>.Fail(404, YouTubeErrors.VideoNotFound);

    private static YouTubeResult<T> SourceMissing<T>() => YouTubeResult<T>.Fail(404, YouTubeErrors.SourceNotFound);

    private static YouTubeResult<T> SourceInvalid<T>() => YouTubeResult<T>.Fail(400, YouTubeErrors.SourceInvalid);
}
