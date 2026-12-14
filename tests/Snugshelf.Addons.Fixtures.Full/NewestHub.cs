using Snugshelf.Addons.Abstractions.Items;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>Home hub <c>newest</c>: the viewer's 20 newest items.</summary>
internal sealed class NewestHub : IAddonHomeHub
{
    public async Task<IReadOnlyList<Guid>> GetAsync(AddonViewer viewer, IItemQuery items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var newest = await items.NewestAsync(viewer, null, null, 20, cancellationToken);
        return newest.Select(i => i.Id).ToList();
    }
}
