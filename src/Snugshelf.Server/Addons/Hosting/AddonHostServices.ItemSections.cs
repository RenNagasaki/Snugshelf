using Snugshelf.Addons.Abstractions.ViewContributions;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IItemSections"/> for addons (contract 1.7.0). The host service is resolved with the first page, because it
/// reads registries that are sealed only after the addons are loaded.
/// </summary>
public sealed class AddonItemSections(IServiceProvider host) : IItemSections
{
    public Task<IItemPage?> OpenAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        host.GetRequiredService<IItemSections>().OpenAsync(request, cancellationToken);
}
