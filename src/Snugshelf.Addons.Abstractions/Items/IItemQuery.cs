namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>
/// Read access to items for addons (host service): only items the viewer sees, never removed ones. Every result holds
/// at most <see cref="MaxLimit"/> items; a larger limit or id list throws <see cref="ArgumentOutOfRangeException"/>.
/// </summary>
public interface IItemQuery
{
    public const int MaxLimit = 500;

    /// <summary>The visible items among <paramref name="itemIds"/>, in the order given; unknown or hidden ids are left out.</summary>
    Task<IReadOnlyList<ItemSummary>> GetByIdsAsync(AddonViewer viewer, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default);

    /// <summary>Items of <paramref name="libraryId"/>, optionally of one <paramref name="kind"/>, sorted by title.</summary>
    Task<ItemSummaryPage> ListAsync(AddonViewer viewer, Guid libraryId, string? kind, int offset, int limit, CancellationToken cancellationToken = default);

    /// <summary>The newest items (by the time they were added), optionally limited to a library and a kind.</summary>
    Task<IReadOnlyList<ItemSummary>> NewestAsync(AddonViewer viewer, Guid? libraryId, string? kind, int limit, CancellationToken cancellationToken = default);

    /// <summary>A random selection that stays the same for the same <paramref name="seed"/> while the candidates do not change.</summary>
    Task<IReadOnlyList<ItemSummary>> RandomAsync(AddonViewer viewer, int seed, Guid? libraryId, string? kind, int limit, CancellationToken cancellationToken = default);
}
