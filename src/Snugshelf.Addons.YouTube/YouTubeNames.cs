namespace Snugshelf.Addons.YouTube;

/// <summary>
/// Names of the contributions listed in <c>addon.json</c>, stored by the host as <c>snugshelf.youtube:&lt;name&gt;</c> (the
/// library type without prefix), so they never change.
/// </summary>
internal static class YouTubeNames
{
    public const string LibraryType = "youtube";

    /// <summary>One user's account link: link, relink, unlink and the feed run of that user.</summary>
    public const string AccountLock = "account";

    public const string FeedsJob = "feeds";
    public const string FeedsTimer = "feeds";
    public const string NotificationCheckJob = "notification-check";
    public const string NotificationCheckTimer = "notification-check";
    public const string RetentionStep = "retention";
    public const string VideoNotification = "video";

    public const string AccountLinkedAudit = "account-linked";
    public const string AccountRelinkedAudit = "account-relinked";
    public const string AccountUnlinkedAudit = "account-unlinked";

    public const string SettingsTab = "youtube";
    public const string VideosRoute = "library/{libraryId:guid}/videos";
    public const string ChannelRoute = "library/{libraryId:guid}/channel/{channelId}";
    public const string PlaylistRoute = "library/{libraryId:guid}/playlist/{playlistId}";
}
