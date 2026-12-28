using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Core.Feeds;
using Snugshelf.Integrations.Feeds.Registries;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The one host adapter of feed sources (decision 12): freezes <see cref="FeedSourceRegistry"/> in start step 8a right after
/// the import sources (each addon's <c>AddonNamedTypes.FeedSource</c> in load order) and serves the instances, every one
/// wrapped in <see cref="GuardedFeedSource"/>. There are no built-in feed sources.
/// </summary>
public sealed class ContractFeedSources(AddonRegistry addons, FeedSourceRegistry registry, AddonServiceCalls calls) : IFeedSources
{
    private IReadOnlyDictionary<string, IFeedSource>? _sources;

    public void Freeze()
    {
        var infos = new List<FeedSourceInfo>();
        var sources = new Dictionary<string, IFeedSource>(StringComparer.Ordinal);
        foreach (var addon in addons.Addons)
        {
            if (addon.Named.FeedSource is not { } source)
                continue;
            infos.Add(new FeedSourceInfo(addon.Id, source.Name, source.LibraryTypes));
            sources[addon.Id] = new GuardedFeedSource(addon, source, calls);
        }

        registry.Freeze(infos);
        Volatile.Write(ref _sources, sources);
    }

    public IFeedSource? For(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        var sources = Volatile.Read(ref _sources) ?? throw new InvalidOperationException("The feed sources are read before start step 8a froze them.");
        return sources.GetValueOrDefault(addonId);
    }
}

/// <summary>
/// ADDONS.md 9.2 for feed sources: an addon serves its feed source while it is loaded, enabled now and lists
/// <c>feedSources</c> in <c>contributes</c> (one <see cref="IAddonAvailability"/> read per snapshot).
/// </summary>
public sealed class ContractFeedSourceSnapshots(AddonRegistry registry, IAddonAvailability availability) : IFeedSourceSnapshots
{
    private static readonly string[] Keys = [AddonContributes.FeedSources];

    public async Task<FeedSourceSnapshot> TakeAsync(CancellationToken cancellationToken)
    {
        var addons = await availability.SnapshotAsync(Keys, cancellationToken).ConfigureAwait(false);
        return new FeedSourceSnapshot(
            registry.Addons.Where(a => addons.Has(a.Id, AddonContributes.FeedSources)).Select(a => a.Id).ToHashSet(StringComparer.Ordinal));
    }
}
