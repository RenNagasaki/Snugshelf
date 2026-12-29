namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>The problem, reason and redirect codes a client sees; public API, so spelled out here.</summary>
internal static class YouTubeCodes
{
    public const string LibraryNotFound = "library.not_found";
    public const string NotLinked = "youtube.not_linked";
    public const string NeedsRelink = "youtube.needs_relink";
    public const string QuotaExceeded = "youtube.quota_exceeded";
    public const string Unreachable = "youtube.unreachable";
    public const string NotSubscribed = "youtube.not_subscribed";
    public const string PlaylistNotFound = "youtube.playlist_not_found";
    public const string VideoNotFound = "youtube.video_not_found";
    public const string SourceInvalid = "youtube.source_invalid";
    public const string SourceNotFound = "youtube.source_not_found";
    public const string StateInvalid = "youtube.state_invalid";
    public const string CursorInvalid = "youtube.cursor_invalid";
    public const string SettingsInvalid = "youtube.settings_invalid";
    public const string OAuthNotConfigured = "youtube.oauth_not_configured";
    public const string OAuthStateInvalid = "youtube.oauth_state_invalid";
    public const string OAuthDenied = "youtube.oauth_denied";
    public const string OAuthFailed = "youtube.oauth_failed";
    public const string GrantRevoked = "youtube.grant_revoked";
    public const string ClientInvalid = "youtube.client_invalid";
    public const string ClientUnauthorized = "youtube.client_unauthorized";
    public const string TokenUnreadable = "youtube.token_unreadable";
    public const string ClientChanged = "youtube.client_changed";
}

internal static class LinkStates
{
    public const string None = "none";
    public const string Active = "active";
    public const string NeedsRelink = "needs-relink";
}

internal sealed record SettingsAnswer(string? ClientId, bool HasSecret, string RedirectUri);

internal sealed record AccountAnswer(bool LinkAvailable, string State, string? Reason, string? ChannelTitle, DateTimeOffset? LinkedAt);

internal sealed record LinkStartAnswer(string Url);

internal sealed record LibraryAnswer(Guid LibraryId, string Name, bool LinkAvailable, string State, string? Reason, string? ChannelTitle);

internal sealed record SubscriptionAnswer(string ChannelId, string Title, string? ThumbUrl, bool Bell);

internal sealed record SubscriptionPageAnswer(IReadOnlyList<SubscriptionAnswer> Items, bool Truncated);

internal sealed record VideoAnswer(string VideoId, string Title, string ChannelId, string ChannelTitle, DateTimeOffset PublishedAt, string ThumbUrl, bool Watched,
    int? PositionSeconds, int? Position, int? DurationSeconds);

internal sealed record FeedPageAnswer(IReadOnlyList<VideoAnswer> Items, string? NextBefore, bool Partial);

internal sealed record UploadsAnswer(string ChannelId, string Title, string? ThumbUrl, bool Bell, IReadOnlyList<VideoAnswer> Items, string? NextPage);

internal sealed record PlaylistSummaryAnswer(string PlaylistId, string Title, string? ThumbUrl, int ItemCount);

internal sealed record PlaylistPageAnswer(IReadOnlyList<PlaylistSummaryAnswer> Items, bool Truncated);

internal sealed record PlaylistAnswer(string PlaylistId, string Title, IReadOnlyList<VideoAnswer> Items, bool Truncated);

internal sealed record VideoStateAnswer(string VideoId, bool Watched, int? PositionSeconds);
