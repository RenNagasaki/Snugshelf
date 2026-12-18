namespace Snugshelf.Core.Entities;

/// <summary>
/// A user's request of a catalogue title for an *arr instance (D146, REQUESTS). It references the title by kind and
/// catalogue id (D166), never an item, so it needs no purge or merge participant. Title, year and poster are copied from
/// the catalogue like <see cref="WatchlistWish"/>.
/// </summary>
public sealed class MediaRequest : Entity, IVersioned
{
    public const int MaxTitleLength = 300;

    public const int MaxDeclineReasonLength = 500;

    public const int MaxFailureCodeLength = 64;

    public Guid UserId { get; set; }

    public DiscoverKind Kind { get; set; }

    public required string CatalogueProvider { get; set; }

    public required string CatalogueKey { get; set; }

    /// <summary>Further ids of the same title, provider id to key (shows: <c>tvdb</c>, Sonarr adds by it); <c>null</c> = none.</summary>
    public Dictionary<string, string>? AlternateIds { get; set; }

    public required string Title { get; set; }

    public int? Year { get; set; }

    public string? PosterPath { get; set; }

    public bool Is4K { get; set; }

    /// <summary>Requested season numbers of a show, ascending and never empty; <c>null</c> for movies.</summary>
    public List<int>? Seasons { get; set; }

    /// <summary>Aired episode numbers per requested season, so the sync checks presence without TMDB.</summary>
    public Dictionary<int, List<int>>? AiredEpisodes { get; set; }

    public DateTimeOffset? AiredEpisodesAt { get; set; }

    public MediaRequestStatus Status { get; set; }

    /// <summary>Resolved at creation; <c>null</c> only after the request target was deleted.</summary>
    public Guid? TargetId { get; set; }

    public int? QualityProfileId { get; set; }

    public string? RootFolderPath { get; set; }

    /// <summary>Tag override; <c>null</c> = the tags of the request target.</summary>
    public List<int>? Tags { get; set; }

    public Guid? ArrInstanceId { get; set; }

    public int? ArrEntryId { get; set; }

    public string? FailureCode { get; set; }

    public Guid? DecidedByUserId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DeclineReason { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public DateTimeOffset? AvailableAt { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>Lifecycle of a <see cref="MediaRequest"/>, stored as text.</summary>
public enum MediaRequestStatus
{
    /// <summary>Waits for an admin.</summary>
    Pending,

    /// <summary>Approved; sending runs or is repeated by the sync.</summary>
    Approved,

    /// <summary>The *arr entry exists and is monitored.</summary>
    Sent,

    Available,
    Declined,
    Failed,
}
