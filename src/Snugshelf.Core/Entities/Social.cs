namespace Snugshelf.Core.Entities;

/// <summary>A user's review of a movie or show on the shelf (D155 (f)), at most one per user and item.</summary>
public sealed class ItemReview : Entity
{
    public const int MaxTextLength = 4000;

    public Guid UserId { get; set; }

    public Guid ItemId { get; set; }

    public required string Text { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A title recommended by one user to another (D155 (g)). Stored by kind and catalogue id, without an item reference, and
/// resolved to a visible item when read. At most one open recommendation per sender, recipient and title.
/// </summary>
public sealed class Recommendation : Entity
{
    public const int MaxNoteLength = 500;

    public Guid FromUserId { get; set; }

    public Guid ToUserId { get; set; }

    public DiscoverKind Kind { get; set; }

    public required string CatalogueProvider { get; set; }

    public required string CatalogueKey { get; set; }

    public string? Note { get; set; }

    /// <summary>Age rating stage of the title when it was recommended (TMDB certification), <c>null</c> = unrated.</summary>
    public int? AgeRating { get; set; }

    /// <summary>
    /// Sent from a library item: the recipient sees it only while seeing a library item of the title (developer
    /// 2026-12-12); <c>false</c> = a Discover title, shown within the age rating.
    /// </summary>
    public bool FromShelf { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? DismissedAt { get; set; }
}

/// <summary>
/// One user blocking another (VIEWS.md 8.2, guideline 1.2): the blocker no longer sees the blocked user's reviews and
/// recommendations. At most one row per pair, never the user themselves.
/// </summary>
public sealed class UserBlock : Entity
{
    public Guid BlockerUserId { get; set; }

    public Guid BlockedUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
