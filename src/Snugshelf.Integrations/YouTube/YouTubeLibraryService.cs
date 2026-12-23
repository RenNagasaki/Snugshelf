using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Problems;
using Snugshelf.Data;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// A YouTube library as its page needs it: the name, whether linking is possible (an OAuth client is stored) and the
/// caller's link (<see cref="State"/> <c>none</c>, <c>active</c>, <c>needs-relink</c> with <see cref="Reason"/>).
/// </summary>
public sealed record YouTubeLibraryView(Guid LibraryId, string Name, bool LinkAvailable, string State, string? Reason, string? ChannelTitle);

/// <summary>A subscribed channel; <see cref="Bell"/> false = the user muted its notifications in Snugshelf.</summary>
public sealed record YouTubeSubscriptionView(string ChannelId, string Title, string? ThumbUrl, bool Bell);

/// <summary>The subscriptions by title; <see cref="Truncated"/> = the account has more than the server reads (40 pages).</summary>
public sealed record YouTubeSubscriptionPage(IReadOnlyList<YouTubeSubscriptionView> Items, bool Truncated);

/// <summary>
/// A video with the caller's state. <see cref="Position"/> only for an entry of an own playlist (0-based among the
/// playable entries); <see cref="DurationSeconds"/> only when the details came from <c>videos.list</c>.
/// </summary>
public sealed record YouTubeVideoView(
    string VideoId,
    string Title,
    string ChannelId,
    string ChannelTitle,
    DateTimeOffset PublishedAt,
    string ThumbUrl,
    bool Watched,
    int? PositionSeconds,
    int? Position = null,
    int? DurationSeconds = null);

/// <summary>
/// New videos of the subscriptions, newest first; <see cref="NextBefore"/> <c>null</c> = end of the feeds' window;
/// <see cref="Partial"/> = some channel feeds are not read yet (ask again).
/// </summary>
public sealed record YouTubeFeedPage(IReadOnlyList<YouTubeVideoView> Items, string? NextBefore, bool Partial);

/// <summary>One page of a subscribed channel's uploads; <see cref="NextPage"/> <c>null</c> = last page.</summary>
public sealed record YouTubeChannelUploads(string ChannelId, string Title, string? ThumbUrl, bool Bell, IReadOnlyList<YouTubeVideoView> Items, string? NextPage);

public sealed record YouTubePlaylistSummary(string PlaylistId, string Title, string? ThumbUrl, int ItemCount);

/// <summary>The own playlists; <see cref="Truncated"/> = more than the server reads (10 pages).</summary>
public sealed record YouTubePlaylistSummaryPage(IReadOnlyList<YouTubePlaylistSummary> Items, bool Truncated);

/// <summary>An own playlist with its playable entries in order (<c>position</c> on each); <see cref="Truncated"/> = more than 20 pages.</summary>
public sealed record YouTubePlaylistDetail(string PlaylistId, string Title, IReadOnlyList<YouTubeVideoView> Items, bool Truncated);

/// <summary>Body of <c>PUT .../videos/{videoId}/state</c>: <c>null</c> keeps a field.</summary>
public sealed record YouTubeVideoStateInput(bool? Watched = null, int? PositionSeconds = null);

/// <summary>The stored state of a video after a change.</summary>
public sealed record YouTubeVideoStateView(string VideoId, bool Watched, int? PositionSeconds);

/// <summary>Body of <c>PUT .../channels/{channelId}/bell</c>.</summary>
public sealed record YouTubeBellInput(bool On);

/// <summary>Where a watch page was opened from (<c>from</c>): the feed, a channel's uploads or an own playlist.</summary>
public sealed record YouTubeSource(string Kind, string? Id)
{
    public const string Feed = "feed";
    public const string Channel = "channel";
    public const string Playlist = "playlist";

    /// <summary><c>feed</c>, <c>channel:&lt;UC...&gt;</c>, <c>playlist:&lt;id&gt;</c>; <c>null</c> = not a source.</summary>
    public static YouTubeSource? Parse(string? value)
    {
        if (value == Feed)
            return new YouTubeSource(Feed, null);
        if (value?.Split(':', 2) is [Channel, var channel] && YouTubeIds.IsChannelId(channel))
            return new YouTubeSource(Channel, channel);
        if (value?.Split(':', 2) is [Playlist, var playlist] && YouTubeIds.IsPlaylistId(playlist))
            return new YouTubeSource(Playlist, playlist);
        return null;
    }
}

/// <summary>
/// The per-user side of a YouTube library (D164): the caller's linked account, live through <see cref="YouTubeLiveData"/>.
/// Every call starts with the library check (a visible <c>youtube</c> library not being deleted, admins every one;
/// else 404 <c>library.not_found</c>); calls that need YouTube data need an active link (409 <c>youtube.not_linked</c>,
/// <c>youtube.needs_relink</c>). Mutes, seen ids and watched states are the only stored rows.
/// </summary>
public sealed class YouTubeLibraryService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    YouTubeLiveData live,
    YouTubeAccountService accounts,
    TimeProvider time)
{
    public const int DefaultLimit = 30;

    public const int MaxLimit = 100;

    public const int MaxPositionSeconds = 7 * 24 * 3600;

    /// <summary>Feeds a feed request reads inline when they are missing or old.</summary>
    public const int InlineFeedFetches = 20;

    /// <summary>Uploads pages <c>next</c> reads after the page with the current video.</summary>
    public const int NextExtraPages = 2;

    /// <summary>Uploads pages <c>next</c> searches for the current video.</summary>
    public const int NextSearchPages = 20;

    private const int Parallelism = 4;

    public async Task<YouTubeResult<YouTubeLibraryView>> LibraryAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is not { } name)
            return LibraryMissing<YouTubeLibraryView>();
        var account = await accounts.GetAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeLibraryView>.Ok(new YouTubeLibraryView(libraryId, name, account.LinkAvailable, account.State, account.Reason, account.ChannelTitle));
    }

    public async Task<YouTubeResult<YouTubeSubscriptionPage>> SubscriptionsAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeSubscriptionPage>();
        var subscriptions = await live.SubscriptionsAsync(viewer.UserId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsOk)
            return subscriptions.As<YouTubeSubscriptionPage>();
        var muted = await MutedAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        var list = subscriptions.Value!.List;
        return YouTubeResult<YouTubeSubscriptionPage>.Ok(new YouTubeSubscriptionPage(
            [.. list.Items.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.ChannelId, StringComparer.Ordinal)
                .Select(s => new YouTubeSubscriptionView(s.ChannelId, s.Title, s.ThumbUrl, !muted.Contains(s.ChannelId)))],
            !list.Complete));
    }

    /// <summary>Switches the bell of a subscribed channel; 404 <c>youtube.not_subscribed</c> for any other channel.</summary>
    public async Task<YouTubeResult<YouTubeSubscriptionView>> SetBellAsync(ItemViewer viewer, Guid libraryId, string channelId, YouTubeBellInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null)
            return YouTubeResult<YouTubeSubscriptionView>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.StateInvalid, "Send { \"on\": true|false }.",
                ProblemText.Of("problems.youtube.state_invalid.bell"));
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeSubscriptionView>();
        var subscription = await SubscriptionAsync(viewer.UserId, channelId, cancellationToken).ConfigureAwait(false);
        if (!subscription.IsOk)
            return subscription.As<YouTubeSubscriptionView>();
        var channel = subscription.Value!;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (input.On)
        {
            await db.YouTubeChannelMutes.Where(m => m.UserId == viewer.UserId && m.ChannelId == channelId).ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        else if (!await db.YouTubeChannelMutes.AnyAsync(m => m.UserId == viewer.UserId && m.ChannelId == channelId, cancellationToken).ConfigureAwait(false))
        {
            db.YouTubeChannelMutes.Add(new YouTubeChannelMute { UserId = viewer.UserId, ChannelId = channelId, CreatedAt = time.GetUtcNow() });
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // A parallel request muted it first; the row is there either way.
            }
        }
        return YouTubeResult<YouTubeSubscriptionView>.Ok(new YouTubeSubscriptionView(channel.ChannelId, channel.Title, channel.ThumbUrl, input.On));
    }

    /// <summary>New videos of every subscription from the channel feeds; <c>before</c> = <c>nextBefore</c> of the previous page.</summary>
    public async Task<YouTubeResult<YouTubeFeedPage>> FeedAsync(ItemViewer viewer, Guid libraryId, string? before, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (limit is < 1 or > MaxLimit)
            return YouTubeResult<YouTubeFeedPage>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.CursorInvalid, $"limit must be 1 to {MaxLimit}.",
                ProblemText.Of("problems.youtube.cursor_invalid.limit", ("max", MaxLimit)));
        (DateTimeOffset At, string VideoId)? cursor = null;
        if (before is { Length: > 0 })
        {
            cursor = DecodeCursor(before);
            if (cursor is null)
                return YouTubeResult<YouTubeFeedPage>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.CursorInvalid, "before is not a cursor of this list.");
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
            next = EncodeCursor(page[^1].PublishedAt, page[^1].VideoId);
        }
        var states = await StatesAsync(viewer.UserId, page.Select(p => p.VideoId), cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeFeedPage>.Ok(new YouTubeFeedPage([.. page.Select(p => View(p, states))], next, partial));
    }

    /// <summary>One page (50) of a subscribed channel's uploads, newest first; 404 <c>youtube.not_subscribed</c>.</summary>
    public async Task<YouTubeResult<YouTubeChannelUploads>> UploadsAsync(ItemViewer viewer, Guid libraryId, string channelId, string? page,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeChannelUploads>();
        var subscription = await SubscriptionAsync(viewer.UserId, channelId, cancellationToken).ConfigureAwait(false);
        if (!subscription.IsOk)
            return subscription.As<YouTubeChannelUploads>();
        var channel = subscription.Value!;
        var uploads = await live.UploadsPageAsync(viewer.UserId, channelId, page is { Length: > 0 } ? page : null, cancellationToken).ConfigureAwait(false);
        if (!uploads.IsOk)
            return uploads.As<YouTubeChannelUploads>();
        var states = await StatesAsync(viewer.UserId, uploads.Value!.Entries.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
        var muted = await MutedAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeChannelUploads>.Ok(new YouTubeChannelUploads(channel.ChannelId, channel.Title, channel.ThumbUrl,
            !muted.Contains(channelId), [.. uploads.Value.Entries.Select(e => View(Of(e, channel), states))], uploads.Value.NextPageToken));
    }

    public async Task<YouTubeResult<YouTubePlaylistSummaryPage>> PlaylistsAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubePlaylistSummaryPage>();
        var playlists = await live.PlaylistsAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
        if (!playlists.IsOk)
            return playlists.As<YouTubePlaylistSummaryPage>();
        return YouTubeResult<YouTubePlaylistSummaryPage>.Ok(new YouTubePlaylistSummaryPage(
            [.. playlists.Value!.Items.Select(p => new YouTubePlaylistSummary(p.PlaylistId, p.Title, p.ThumbUrl, p.ItemCount))], !playlists.Value.Complete));
    }

    /// <summary>An own playlist with its entries; 404 <c>youtube.playlist_not_found</c> for any other playlist.</summary>
    public async Task<YouTubeResult<YouTubePlaylistDetail>> PlaylistAsync(ItemViewer viewer, Guid libraryId, string playlistId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubePlaylistDetail>();
        var owned = await OwnPlaylistAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
        if (!owned.IsOk)
            return owned.As<YouTubePlaylistDetail>();
        var entries = await live.PlaylistEntriesAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
        if (!entries.IsOk)
            return entries.As<YouTubePlaylistDetail>();
        var states = await StatesAsync(viewer.UserId, entries.Value!.Entries.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubePlaylistDetail>.Ok(new YouTubePlaylistDetail(playlistId, owned.Value!.Title,
            [.. entries.Value.Entries.Select((e, i) => View(Of(e, null), states) with { Position = i })], !entries.Value.Complete));
    }

    /// <summary>
    /// One video: of a subscribed channel, or with <paramref name="from"/> <c>playlist:&lt;id&gt;</c> an entry of that own
    /// playlist (<paramref name="position"/> picks the entry when the video is in it more than once). 404 <c>youtube.video_not_found</c>.
    /// </summary>
    public async Task<YouTubeResult<YouTubeVideoView>> VideoAsync(ItemViewer viewer, Guid libraryId, string videoId, string? from, int? position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoView>();
        if (!YouTubeIds.IsVideoId(videoId))
            return VideoMissing();
        var source = from is null ? null : YouTubeSource.Parse(from);
        if (from is not null && source is null)
            return SourceInvalid<YouTubeVideoView>();
        var details = await live.VideosAsync(viewer.UserId, [videoId], cancellationToken).ConfigureAwait(false);
        if (!details.IsOk)
            return details.As<YouTubeVideoView>();
        if (!details.Value!.Found.TryGetValue(videoId, out var info))
            return VideoMissing();
        int? at = null;
        if (source is { Kind: YouTubeSource.Playlist, Id: { } playlistId })
        {
            var entries = await PlaylistEntriesAsync(viewer.UserId, playlistId, cancellationToken).ConfigureAwait(false);
            if (entries.IsOk)
                at = IndexIn(entries.Value!, videoId, position);
        }
        if (at is null)
        {
            var subscriptions = await live.SubscriptionsAsync(viewer.UserId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
            if (!subscriptions.IsOk)
                return subscriptions.As<YouTubeVideoView>();
            if (!subscriptions.Value!.List.Items.Any(s => s.ChannelId == info.ChannelId))
                return VideoMissing();
        }
        var states = await StatesAsync(viewer.UserId, [videoId], cancellationToken).ConfigureAwait(false);
        return YouTubeResult<YouTubeVideoView>.Ok(View(Of(info), states) with { Position = at });
    }

    /// <summary>Sets watched (now or cleared) and the position; the state is per user and video, stored without asking YouTube.</summary>
    public async Task<YouTubeResult<YouTubeVideoStateView>> SetStateAsync(ItemViewer viewer, Guid libraryId, string videoId, YouTubeVideoStateInput? input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (input is null || (input.Watched is null && input.PositionSeconds is null) || input.PositionSeconds is < 0 or > MaxPositionSeconds)
            return YouTubeResult<YouTubeVideoStateView>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.StateInvalid,
                $"Send watched and/or positionSeconds (0 to {MaxPositionSeconds}).",
                ProblemText.Of("problems.youtube.state_invalid.position", ("max", MaxPositionSeconds)));
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoStateView>();
        if (!YouTubeIds.IsVideoId(videoId))
            return VideoMissing().As<YouTubeVideoStateView>();
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (!await db.YouTubeAccountLinks.AnyAsync(l => l.UserId == viewer.UserId, cancellationToken).ConfigureAwait(false))
                return YouTubeResult<YouTubeVideoStateView>.Fail(StatusCodes.Status409Conflict, YouTubeErrors.NotLinked, "No YouTube account is linked.");
            var state = await db.FeedEntryStates
                .SingleOrDefaultAsync(s => s.UserId == viewer.UserId && s.SourceKind == TransitionalFeeds.YouTubeSourceKind && s.ExternalId == videoId, cancellationToken)
                .ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (state is null)
            {
                state = new FeedEntryState { UserId = viewer.UserId, SourceKind = TransitionalFeeds.YouTubeSourceKind, ExternalId = videoId };
                db.FeedEntryStates.Add(state);
            }
            if (input.Watched is { } watched)
                state.WatchedAt = watched ? state.WatchedAt ?? now : null;
            if (input.PositionSeconds is { } position)
                state.PositionSeconds = position;
            state.UpdatedAt = now;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                continue;
            }
            return YouTubeResult<YouTubeVideoStateView>.Ok(new YouTubeVideoStateView(videoId, state.WatchedAt is not null, state.PositionSeconds));
        }
    }

    /// <summary>
    /// The video after <paramref name="videoId"/> in its source (D164 (6)): feed and channel the next older one not watched
    /// (a channel reads at most <see cref="NextExtraPages"/> more uploads pages), a playlist the next position.
    /// <c>Ok(null)</c> = end of the list or the current video is not in it; 404 <c>youtube.source_not_found</c> for a
    /// channel not subscribed or a playlist not owned.
    /// </summary>
    public async Task<YouTubeResult<YouTubeVideoView?>> NextAsync(ItemViewer viewer, Guid libraryId, string videoId, string? from, int? position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (await NameAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false) is null)
            return LibraryMissing<YouTubeVideoView?>();
        if (YouTubeSource.Parse(from) is not { } source)
            return SourceInvalid<YouTubeVideoView?>();
        switch (source.Kind)
        {
            case YouTubeSource.Feed:
            {
                var feed = await FeedEntriesAsync(viewer.UserId, cancellationToken).ConfigureAwait(false);
                if (!feed.IsOk)
                    return feed.As<YouTubeVideoView?>();
                var entries = feed.Value!.Entries;
                var index = entries.FindIndex(e => e.VideoId == videoId);
                if (index < 0)
                    return YouTubeResult<YouTubeVideoView?>.Ok(null);
                var later = entries.Skip(index + 1).ToList();
                var states = await StatesAsync(viewer.UserId, later.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
                var next = later.FirstOrDefault(e => states.GetValueOrDefault(e.VideoId)?.WatchedAt is null);
                return YouTubeResult<YouTubeVideoView?>.Ok(next is null ? null : View(next, states));
            }
            case YouTubeSource.Channel:
            {
                var channelId = source.Id!;
                var subscription = await SubscriptionAsync(viewer.UserId, channelId, cancellationToken).ConfigureAwait(false);
                if (subscription.Code == YouTubeErrors.NotSubscribed)
                    return SourceMissing();
                if (!subscription.IsOk)
                    return subscription.As<YouTubeVideoView?>();
                var channel = subscription.Value!;
                string? page = null;
                int? foundOn = null;
                for (var n = 0; n < NextSearchPages && (foundOn is null || n <= foundOn + NextExtraPages); n++)
                {
                    var uploads = await live.UploadsPageAsync(viewer.UserId, channelId, page, cancellationToken).ConfigureAwait(false);
                    if (!uploads.IsOk)
                        return uploads.As<YouTubeVideoView?>();
                    var entries = uploads.Value!.Entries;
                    var start = 0;
                    if (foundOn is null)
                    {
                        var index = entries.ToList().FindIndex(e => e.VideoId == videoId);
                        if (index >= 0)
                        {
                            foundOn = n;
                            start = index + 1;
                        }
                    }
                    if (foundOn is not null)
                    {
                        var candidates = entries.Skip(start).ToList();
                        var states = await StatesAsync(viewer.UserId, candidates.Select(e => e.VideoId), cancellationToken).ConfigureAwait(false);
                        if (candidates.FirstOrDefault(e => states.GetValueOrDefault(e.VideoId)?.WatchedAt is null) is { } next)
                            return YouTubeResult<YouTubeVideoView?>.Ok(View(Of(next, channel), states));
                    }
                    page = uploads.Value.NextPageToken;
                    if (page is null)
                        break;
                }
                return YouTubeResult<YouTubeVideoView?>.Ok(null);
            }
            default:
            {
                var entries = await PlaylistEntriesAsync(viewer.UserId, source.Id!, cancellationToken).ConfigureAwait(false);
                if (!entries.IsOk)
                    return entries.As<YouTubeVideoView?>();
                if (IndexIn(entries.Value!, videoId, position) is not { } index || index + 1 >= entries.Value!.Entries.Count)
                    return YouTubeResult<YouTubeVideoView?>.Ok(null);
                var next = entries.Value.Entries[index + 1];
                var states = await StatesAsync(viewer.UserId, [next.VideoId], cancellationToken).ConfigureAwait(false);
                return YouTubeResult<YouTubeVideoView?>.Ok(View(Of(next, null), states) with { Position = index + 1 });
            }
        }
    }

    private sealed record FeedVideo(string VideoId, string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt);

    private sealed record FeedEntries(List<FeedVideo> Entries, bool Partial);

    /// <summary>Every entry of the subscribed channels' feeds, newest first (ties by video id), deduplicated.</summary>
    private async Task<YouTubeResult<FeedEntries>> FeedEntriesAsync(Guid userId, CancellationToken cancellationToken)
    {
        var subscriptions = await live.SubscriptionsAsync(userId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsOk)
            return subscriptions.As<FeedEntries>();
        var channels = subscriptions.Value!.List.Items;
        var feeds = new ConcurrentDictionary<string, YouTubeCachedFeed>(StringComparer.Ordinal);
        var refresh = new List<YouTubeSubscription>();
        foreach (var channel in channels)
        {
            if (await live.FeedAsync(channel.ChannelId, fetch: false, cancellationToken).ConfigureAwait(false) is { } cached)
                feeds[channel.ChannelId] = cached;
            if (!live.HasFreshFeed(channel.ChannelId))
                refresh.Add(channel);
        }
        var inline = refresh.OrderBy(c => feeds.ContainsKey(c.ChannelId)).Take(InlineFeedFetches).ToList();
        await Parallel.ForEachAsync(inline, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = cancellationToken }, async (channel, ct) =>
        {
            if (await live.FeedAsync(channel.ChannelId, fetch: true, ct).ConfigureAwait(false) is { } fetched)
                feeds[channel.ChannelId] = fetched;
        }).ConfigureAwait(false);
        var partial = channels.Any(c => !feeds.ContainsKey(c.ChannelId));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = channels
            .Where(c => feeds.ContainsKey(c.ChannelId))
            .SelectMany(c => feeds[c.ChannelId].Feed.Entries.Select(e => new FeedVideo(e.VideoId, e.Title, c.ChannelId, c.Title, e.PublishedAt)))
            .OrderByDescending(e => e.PublishedAt).ThenByDescending(e => e.VideoId, StringComparer.Ordinal)
            .Where(e => seen.Add(e.VideoId))
            .ToList();
        return YouTubeResult<FeedEntries>.Ok(new FeedEntries(entries, partial));
    }

    private async Task<YouTubeResult<YouTubeSubscription>> SubscriptionAsync(Guid userId, string channelId, CancellationToken cancellationToken)
    {
        var subscriptions = await live.SubscriptionsAsync(userId, YouTubeLiveData.SubscriptionsMaxAge, cancellationToken).ConfigureAwait(false);
        if (!subscriptions.IsOk)
            return subscriptions.As<YouTubeSubscription>();
        return subscriptions.Value!.List.Items.FirstOrDefault(s => s.ChannelId == channelId) is { } found
            ? YouTubeResult<YouTubeSubscription>.Ok(found)
            : YouTubeResult<YouTubeSubscription>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.NotSubscribed, "The linked account does not subscribe to this channel.");
    }

    private async Task<YouTubeResult<YouTubePlaylistInfo>> OwnPlaylistAsync(Guid userId, string playlistId, CancellationToken cancellationToken)
    {
        var playlists = await live.PlaylistsAsync(userId, cancellationToken).ConfigureAwait(false);
        if (!playlists.IsOk)
            return playlists.As<YouTubePlaylistInfo>();
        return playlists.Value!.Items.FirstOrDefault(p => p.PlaylistId == playlistId) is { } found
            ? YouTubeResult<YouTubePlaylistInfo>.Ok(found)
            : YouTubeResult<YouTubePlaylistInfo>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.PlaylistNotFound, "Not a playlist of the linked account.");
    }

    /// <summary>Entries of an own playlist; a foreign playlist is 404 <c>youtube.source_not_found</c>.</summary>
    private async Task<YouTubeResult<YouTubePlaylistEntries>> PlaylistEntriesAsync(Guid userId, string playlistId, CancellationToken cancellationToken)
    {
        var owned = await OwnPlaylistAsync(userId, playlistId, cancellationToken).ConfigureAwait(false);
        if (owned.Code == YouTubeErrors.PlaylistNotFound)
            return SourceMissing().As<YouTubePlaylistEntries>();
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

    private async Task<HashSet<string>> MutedAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return (await db.YouTubeChannelMutes.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.ChannelId).ToListAsync(cancellationToken)
            .ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
    }

    private async Task<Dictionary<string, FeedEntryState>> StatesAsync(Guid userId, IEnumerable<string> videoIds, CancellationToken cancellationToken)
    {
        var ids = videoIds.Distinct(StringComparer.Ordinal).ToList();
        var result = new Dictionary<string, FeedEntryState>(StringComparer.Ordinal);
        if (ids.Count == 0)
            return result;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var chunk in ids.Chunk(500))
        {
            foreach (var state in await db.FeedEntryStates.AsNoTracking()
                         .Where(s => s.UserId == userId && s.SourceKind == TransitionalFeeds.YouTubeSourceKind && chunk.Contains(s.ExternalId))
                         .ToListAsync(cancellationToken).ConfigureAwait(false))
                result[state.ExternalId] = state;
        }
        return result;
    }

    private static FeedVideo Of(YouTubePlaylistEntry entry, YouTubeSubscription? channel) =>
        new(entry.VideoId, entry.Title, channel?.ChannelId ?? entry.ChannelId ?? "", channel?.Title ?? entry.ChannelTitle ?? "", entry.PublishedAt);

    private static FeedVideo Of(YouTubeVideoInfo info) => new(info.VideoId, info.Title, info.ChannelId, info.ChannelTitle, info.PublishedAt);

    private static YouTubeVideoView View(FeedVideo video, Dictionary<string, FeedEntryState> states)
    {
        var state = states.GetValueOrDefault(video.VideoId);
        return new YouTubeVideoView(video.VideoId, video.Title, video.ChannelId, video.ChannelTitle, video.PublishedAt, YouTubeApi.ThumbnailUrl(video.VideoId),
            state?.WatchedAt is not null, state?.PositionSeconds);
    }

    private async Task<string?> NameAsync(ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken)
    {
        if (!viewer.IsAdmin && !viewer.LibraryIds.Contains(libraryId))
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId && l.Type == LibraryTypeNames.YouTube && l.DeletingAt == null)
            .Select(l => l.Name).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private static YouTubeResult<T> LibraryMissing<T>() =>
        YouTubeResult<T>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.LibraryNotFound, "YouTube library not found.");

    private static YouTubeResult<YouTubeVideoView> VideoMissing() =>
        YouTubeResult<YouTubeVideoView>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.VideoNotFound, "Video not found.");

    private static YouTubeResult<YouTubeVideoView?> SourceMissing() =>
        YouTubeResult<YouTubeVideoView?>.Fail(StatusCodes.Status404NotFound, YouTubeErrors.SourceNotFound, "The source is not a subscription or an own playlist.");

    private static YouTubeResult<T> SourceInvalid<T>() =>
        YouTubeResult<T>.Fail(StatusCodes.Status400BadRequest, YouTubeErrors.SourceInvalid, "from must be feed, channel:<channel id> or playlist:<playlist id>.");

    /// <summary>Cursor = publish time (UTC ticks) and video id, so a page boundary survives a refreshed feed cache.</summary>
    internal static string EncodeCursor(DateTimeOffset at, string videoId)
    {
        var id = Encoding.ASCII.GetBytes(videoId);
        var bytes = new byte[8 + id.Length];
        BinaryPrimitives.WriteInt64BigEndian(bytes, at.UtcTicks);
        id.CopyTo(bytes, 8);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static (DateTimeOffset At, string VideoId)? DecodeCursor(string text)
    {
        if (text.Length > 64)
            return null;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var bytes = Convert.FromBase64String(padded);
            if (bytes.Length <= 8)
                return null;
            var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
            var videoId = Encoding.ASCII.GetString(bytes, 8, bytes.Length - 8);
            if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks || !YouTubeIds.IsVideoId(videoId))
                return null;
            return (new DateTimeOffset(ticks, TimeSpan.Zero), videoId);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
