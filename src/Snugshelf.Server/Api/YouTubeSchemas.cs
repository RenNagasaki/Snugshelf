namespace Snugshelf.Server.Api.YouTube;

// The addon answers with types of its own; these are the shapes of the public API it has to match.

/// <summary><c>GET /youtube/settings</c>: the stored client without its secret, plus the redirect URI to register at Google.</summary>
public sealed record YouTubeSettingsResponse(string? ClientId, bool HasSecret, string RedirectUri);

/// <summary>
/// Body of <c>PUT /youtube/settings</c>. Each field: <c>null</c> (or missing) keeps the stored value, an empty string
/// removes it, anything else replaces it.
/// </summary>
public sealed record YouTubeSettingsInput(string? ClientId = null, string? ClientSecret = null);

/// <summary>
/// The caller's link as <c>getYouTubeAccount</c> shows it: <see cref="LinkAvailable"/> = an OAuth client is stored;
/// <see cref="State"/> <c>none</c>, <c>active</c> or <c>needs-relink</c> with its <see cref="Reason"/>; the own channel title.
/// </summary>
public sealed record YouTubeAccountView(bool LinkAvailable, string State, string? Reason, string? ChannelTitle, DateTimeOffset? LinkedAt);

/// <summary><c>startYouTubeAccountLink</c>: the Google consent URL the client opens.</summary>
public sealed record YouTubeLinkStart(string Url);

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
