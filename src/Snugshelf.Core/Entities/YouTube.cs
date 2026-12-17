namespace Snugshelf.Core.Entities;

/// <summary>Lengths of YouTube ids and texts (D155 (i), D164).</summary>
public static class YouTubeLimits
{
    public const int MaxChannelIdLength = 64;

    public const int MaxVideoIdLength = 32;

    public const int MaxTitleLength = 300;
}

/// <summary>
/// The user's linked YouTube account (D164): one per user, the refresh token encrypted with Data Protection (purpose
/// <c>youtube-account</c>), never returned, logged or exported. <see cref="GoogleChannelId"/> and <see cref="Title"/>
/// are API data of the account (refreshed daily, deleted 30 days after the link went to <c>needs-relink</c>).
/// </summary>
public sealed class YouTubeAccountLink : Entity
{
    public const string Active = "active";

    public const string NeedsRelink = "needs-relink";

    public const int MaxStateLength = 16;

    public const int MaxReasonLength = 64;

    public const int MaxClientIdLength = 300;

    public const int MaxEncryptedTokenLength = 4000;

    public Guid UserId { get; set; }

    public string? GoogleChannelId { get; set; }

    public string? Title { get; set; }

    public DateTimeOffset? TitleRefreshedAt { get; set; }

    public required string RefreshTokenEncrypted { get; set; }

    /// <summary>Set at link and relink: feed entries published before it never notify.</summary>
    public DateTimeOffset FeedBaselineAt { get; set; }

    /// <summary>The OAuth client id the token was issued to; another stored client id makes the link <c>needs-relink</c>.</summary>
    public required string ClientIdAtLink { get; set; }

    /// <summary><see cref="Active"/> or <see cref="NeedsRelink"/>.</summary>
    public required string State { get; set; }

    /// <summary>Error code why the link needs a relink (<c>youtube.*</c>), null while active.</summary>
    public string? RelinkReason { get; set; }

    public DateTimeOffset LinkedAt { get; set; }

    public DateTimeOffset? NeedsRelinkSince { get; set; }
}

/// <summary>A channel the user switched the Snugshelf bell off for (D164 (5)): its new videos do not notify.</summary>
public sealed class YouTubeChannelMute : Entity
{
    public Guid UserId { get; set; }

    public required string ChannelId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>
/// A feed entry the ticker has seen for the user (deduplication of notifications, D164 (4)); <see cref="SeenAt"/> is
/// refreshed while the feed lists it, so the row goes 30 days after it left the feed.
/// </summary>
public sealed class YouTubeSeenVideo : Entity
{
    public Guid UserId { get; set; }

    public required string VideoId { get; set; }

    public required string ChannelId { get; set; }

    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>Watched state and position of a YouTube video per user (D164 (7)), Snugshelf data keyed by the video id.</summary>
public sealed class YouTubeVideoState : Entity
{
    public Guid UserId { get; set; }

    public required string VideoId { get; set; }

    public DateTimeOffset? WatchedAt { get; set; }

    public int? PositionSeconds { get; set; }

    /// <summary>Last change; states not changed for 180 days go (housekeeping step <c>youtube</c>).</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}
