using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// ADDONS.md 9.2 for the service points: an addon serves request backends or media managers while it is loaded, enabled
/// now and lists <c>requestBackends</c> or <c>mediaManagers</c> in <c>contributes</c> (one <see cref="IAddonAvailability"/>
/// read per snapshot). Built-ins always count (<see cref="IServicePointRegistry.Available"/>).
/// </summary>
public sealed class ContractServiceSnapshots(AddonRegistry registry, IAddonAvailability availability) : IServiceSnapshots
{
    private static readonly string[] Keys = [AddonContributes.RequestBackends, AddonContributes.MediaManagers];

    public async Task<ServiceSnapshot> TakeAsync(CancellationToken cancellationToken)
    {
        var addons = await availability.SnapshotAsync(Keys, cancellationToken).ConfigureAwait(false);
        return new ServiceSnapshot(
            registry.Addons.Where(a => addons.Has(a.Id, AddonContributes.RequestBackends)).Select(a => a.Id).ToHashSet(StringComparer.Ordinal),
            registry.Addons.Where(a => addons.Has(a.Id, AddonContributes.MediaManagers)).Select(a => a.Id).ToHashSet(StringComparer.Ordinal));
    }
}
