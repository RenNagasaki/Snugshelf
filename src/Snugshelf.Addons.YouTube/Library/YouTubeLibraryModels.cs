namespace Snugshelf.Addons.YouTube;

// The answers of the library operations: names, order and null members are those of the host's schemas for the same operations.

/// <summary>
/// A YouTube library as its page needs it: the name, whether linking is possible (an OAuth client is stored) and the
/// caller's link (<see cref="State"/> <c>none</c>, <c>active</c>, <c>needs-relink</c> with <see cref="Reason"/>).
/// </summary>
internal sealed record YouTubeLibraryView(Guid LibraryId, string Name, bool LinkAvailable, string State, string? Reason, string? ChannelTitle);

/// <summary>A subscribed channel; <see cref="Bell"/> false = the user muted its notifications in Snugshelf.</summary>
internal sealed record YouTubeSubscriptionView(string ChannelId, string Title, string? ThumbUrl, bool Bell);

/// <summary>The subscriptions by title; <see cref="Truncated"/> = the account has more than the server reads (40 pages).</summary>
internal sealed record YouTubeSubscriptionPage(IReadOnlyList<YouTubeSubscriptionView> Items, bool Truncated);

/// <summary>
/// A video with the caller's state. <see cref="Position"/> only for an entry of an own playlist (0-based among the
/// playable entries); <see cref="DurationSeconds"/> only when the details came from <c>videos.list</c>.
/// </summary>
internal sealed record YouTubeVideoView(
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
internal sealed record YouTubeFeedPage(IReadOnlyList<YouTubeVideoView> Items, string? NextBefore, bool Partial);

/// <summary>One page of a subscribed channel's uploads; <see cref="NextPage"/> <c>null</c> = last page.</summary>
internal sealed record YouTubeChannelUploads(string ChannelId, string Title, string? ThumbUrl, bool Bell, IReadOnlyList<YouTubeVideoView> Items, string? NextPage);

internal sealed record YouTubePlaylistSummary(string PlaylistId, string Title, string? ThumbUrl, int ItemCount);

/// <summary>The own playlists; <see cref="Truncated"/> = more than the server reads (10 pages).</summary>
internal sealed record YouTubePlaylistSummaryPage(IReadOnlyList<YouTubePlaylistSummary> Items, bool Truncated);

/// <summary>An own playlist with its playable entries in order (<c>position</c> on each); <see cref="Truncated"/> = more than 20 pages.</summary>
internal sealed record YouTubePlaylistDetail(string PlaylistId, string Title, IReadOnlyList<YouTubeVideoView> Items, bool Truncated);

/// <summary>Body of <c>PUT .../videos/{videoId}/state</c>: <c>null</c> keeps a field.</summary>
internal sealed record YouTubeVideoStateInput(bool? Watched = null, int? PositionSeconds = null);

/// <summary>The stored state of a video after a change.</summary>
internal sealed record YouTubeVideoStateView(string VideoId, bool Watched, int? PositionSeconds);

/// <summary>Body of <c>PUT .../channels/{channelId}/bell</c>.</summary>
internal sealed record YouTubeBellInput(bool On);

/// <summary>Where a watch page was opened from (<c>from</c>): the feed, a channel's uploads or an own playlist.</summary>
internal sealed record YouTubeSource(string Kind, string? Id)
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
