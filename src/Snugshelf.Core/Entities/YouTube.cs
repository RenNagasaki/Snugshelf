namespace Snugshelf.Core.Entities;

/// <summary>A YouTube channel at least one user follows (D155 (i)), fetched through its RSS feed.</summary>
public sealed class YouTubeChannel : Entity
{
    public const int MaxChannelIdLength = 64;

    public const int MaxTitleLength = 300;

    public const int MaxUrlLength = 1000;

    public const int MaxETagLength = 300;

    /// <summary>YouTube channel id (<c>UC...</c>), unique.</summary>
    public required string ChannelId { get; set; }

    public required string Title { get; set; }

    public string? ThumbUrl { get; set; }

    public string? FeedETag { get; set; }

    public string? FeedLastModified { get; set; }

    public DateTimeOffset? LastFetchedAt { get; set; }

    /// <summary>Failed feed fetches in a row; three raise an admin notice, a success resets it.</summary>
    public int FailedRuns { get; set; }
}

/// <summary>A user follows a channel inside one YouTube library.</summary>
public sealed class YouTubeFollow : Entity
{
    public Guid UserId { get; set; }

    public Guid LibraryId { get; set; }

    public Guid YouTubeChannelId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A video listed by a channel feed. Rows older than 30 days are refreshed or deleted (YouTube API policy III.E.4).</summary>
public sealed class YouTubeVideo : Entity
{
    public const int MaxVideoIdLength = 32;

    /// <summary>YouTube video id, unique.</summary>
    public required string VideoId { get; set; }

    public Guid YouTubeChannelId { get; set; }

    public required string Title { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    public string? ThumbUrl { get; set; }

    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>The embedded player reported the video as removed or private.</summary>
    public bool Unavailable { get; set; }
}

/// <summary>Watched state of a YouTube video per user; no foreign key to the video, so it survives a refreshed row.</summary>
public sealed class YouTubeVideoState : Entity
{
    public Guid UserId { get; set; }

    public required string VideoId { get; set; }

    public DateTimeOffset? WatchedAt { get; set; }

    public int? PositionSeconds { get; set; }
}
