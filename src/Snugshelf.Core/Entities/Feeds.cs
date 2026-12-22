namespace Snugshelf.Core.Entities;

/// <summary>A source of feed entries an addon fetches (ADDONS.md 6.3), e.g. a channel. No core code writes it yet.</summary>
public sealed class FeedSource : Entity
{
    public const int MaxAddonIdLength = 100;

    public const int MaxExternalIdLength = 200;

    public const int MaxTitleLength = 500;

    public const int MaxThumbnailUrlLength = 2048;

    public const int MaxFetchStateLength = 8000;

    public required string AddonId { get; set; }

    public required string ExternalId { get; set; }

    public required string Title { get; set; }

    public string? ThumbnailUrl { get; set; }

    /// <summary>JSON of the owning addon (cursor, etag), <c>null</c> before the first fetch.</summary>
    public string? FetchState { get; set; }

    public DateTimeOffset? LastFetchedAt { get; set; }

    public int FailedRuns { get; set; }
}

/// <summary>A user following a <see cref="FeedSource"/> in a library; goes with its user or library, blocks deleting its source (D172).</summary>
public sealed class FeedFollow : Entity
{
    public Guid UserId { get; set; }

    public Guid LibraryId { get; set; }

    public Guid FeedSourceId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>One entry of a <see cref="FeedSource"/> (a video, an episode).</summary>
public sealed class FeedEntry : Entity
{
    public const int MaxExternalIdLength = 200;

    public const int MaxTitleLength = 500;

    public const int MaxThumbnailUrlLength = 2048;

    public Guid FeedSourceId { get; set; }

    public required string ExternalId { get; set; }

    public required string Title { get; set; }

    public DateTimeOffset PublishedAt { get; set; }

    public string? ThumbnailUrl { get; set; }

    public DateTimeOffset FetchedAt { get; set; }

    /// <summary>When the source stopped listing the entry, <c>null</c> while available.</summary>
    public DateTimeOffset? UnavailableAt { get; set; }
}

/// <summary>
/// Watched state and position of a feed entry per user (D164 (7)), keyed by the owning addon's id and the entry's
/// external id, so it needs no <see cref="FeedEntry"/> row.
/// </summary>
public sealed class FeedEntryState : Entity
{
    public const int MaxSourceKindLength = 100;

    public const int MaxExternalIdLength = 200;

    public Guid UserId { get; set; }

    /// <summary>The owning addon id (<see cref="TransitionalFeeds.YouTubeSourceKind"/>).</summary>
    public required string SourceKind { get; set; }

    public required string ExternalId { get; set; }

    public DateTimeOffset? WatchedAt { get; set; }

    public int? PositionSeconds { get; set; }

    /// <summary>Last change; YouTube states not changed for 180 days go (housekeeping step <c>youtube</c>).</summary>
    public DateTimeOffset UpdatedAt { get; set; }
}

// Transitional: the addon id the YouTube states carry until the YouTube addon plan moves the YouTube code into
// snugshelf.youtube and removes this class.
public static class TransitionalFeeds
{
    public const string YouTubeSourceKind = "snugshelf.youtube";
}
