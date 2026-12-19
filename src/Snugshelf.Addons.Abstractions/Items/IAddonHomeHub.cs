namespace Snugshelf.Addons.Abstractions.Items;

/// <summary>
/// A hub of the home page (registered with <c>AddHomeHub</c>, order 100..199). Returns item ids only; the host builds
/// the cards and filters them again by visibility. An empty result hides the hub.
/// </summary>
public interface IAddonHomeHub
{
    Task<IReadOnlyList<Guid>> GetAsync(AddonViewer viewer, IItemQuery items, CancellationToken cancellationToken);
}
