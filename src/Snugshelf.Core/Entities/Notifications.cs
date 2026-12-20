namespace Snugshelf.Core.Entities;

/// <summary>
/// One entry of a user's notification box (D155). <see cref="DedupeKey"/> is unique per user and kind, so the same
/// event never notifies twice; a deleted entry stays as a tombstone (<see cref="DeletedAt"/>) until retention. The
/// target columns carry no foreign key: an entry whose target the user can no longer see is neither listed nor counted.
/// </summary>
public sealed class UserNotification : Entity
{
    /// <summary>Fits <c>&lt;addonId&gt;:&lt;name&gt;</c> of an addon kind (D168 (10)).</summary>
    public const int MaxKindLength = 200;

    public const int MaxDedupeKeyLength = 200;

    public const int MaxPayloadLength = 4000;

    public Guid UserId { get; set; }

    /// <summary>A kind of <c>Snugshelf.Core.Notifications.INotificationKinds</c>: core or <c>&lt;addonId&gt;:&lt;name&gt;</c>.</summary>
    public required string Kind { get; set; }

    public required string DedupeKey { get; set; }

    public Guid? TargetItemId { get; set; }

    public Guid? TargetLibraryId { get; set; }

    public DiscoverKind? TargetKind { get; set; }

    public string? TargetCatalogueProvider { get; set; }

    public string? TargetCatalogueKey { get; set; }

    /// <summary>Age rating of a Discover target, compared with the viewer like a Discover title.</summary>
    public int? TargetAgeRating { get; set; }

    /// <summary>Small JSON object of ids; titles are resolved at read time.</summary>
    public string PayloadJson { get; set; } = "{}";

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ReadAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}
