using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// "Not active = absent" (D169 (5)): a registered provider counts while its addon is enabled and lists the provider key
/// in <c>contributes</c> (<see cref="IAddonAvailability"/>, one read per snapshot) and the provider reports itself
/// active. A built-in only asks <c>IsActive</c>; a throwing <c>IsActive</c> of an addon counts as inactive.
/// </summary>
public sealed class ContractProviderSnapshots(
    IMetadataProviderRegistry metadataRegistry,
    ICatalogueProviderRegistry catalogueRegistry,
    IMetadataProviders metadataProviders,
    ICatalogueProviders catalogueProviders,
    IAddonAvailability availability) : IProviderSnapshots
{
    private static readonly string[] Keys = [AddonContributes.MetadataProviders, AddonContributes.CatalogueProviders];

    public async Task<ProviderSnapshot> TakeAsync(CancellationToken cancellationToken)
    {
        var addons = await availability.SnapshotAsync(Keys, cancellationToken).ConfigureAwait(false);
        var metadata = metadataRegistry.All
            .Where(p => (p.AddonId is null || addons.Has(p.AddonId, AddonContributes.MetadataProviders)) && metadataProviders.Find(p.Id)?.IsActive == true)
            .Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var catalogue = catalogueRegistry.All
            .Where(p => (p.AddonId is null || addons.Has(p.AddonId, AddonContributes.CatalogueProviders)) && catalogueProviders.Find(p.Id)?.IsActive == true)
            .Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return new ProviderSnapshot(metadata, catalogue);
    }
}
