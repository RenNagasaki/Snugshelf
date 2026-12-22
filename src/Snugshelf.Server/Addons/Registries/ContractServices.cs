using Snugshelf.Core.Entities;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Integrations.Registries;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The one host adapter of request backends and media managers (decision 13): freezes <see cref="RequestBackendRegistry"/>
/// and <see cref="MediaManagerRegistry"/> right after the catalogue providers (built-ins in registration order, then addon
/// registrations by addon id and registration order) and serves the contract instances. Static members are read once
/// here; an addon whose members throw while read is left out of that point (reported). A built-in runs unguarded; an
/// addon instance is a <see cref="GuardedRequestBackend"/> or <see cref="GuardedMediaManager"/>.
/// </summary>
public sealed class ContractServices(
    IEnumerable<IBuiltInRequestBackend> builtInBackends,
    IEnumerable<IBuiltInMediaManager> builtInManagers,
    AddonRegistry addons,
    RequestBackendRegistry backendRegistry,
    MediaManagerRegistry managerRegistry,
    AddonServiceCalls calls) : IRequestBackends, IMediaManagers
{
    private IReadOnlyDictionary<(string AddonId, string Kind), IRequestBackend>? _backends;
    private IReadOnlyDictionary<(string AddonId, string Kind), IMediaManager>? _managers;

    public void Freeze()
    {
        var backends = new List<(ServicePointInfo Info, IRequestBackend Backend)>();
        var managers = new List<(ServicePointInfo Info, IMediaManager Manager)>();
        var builtInBackendList = builtInBackends.ToList();
        var builtInManagerList = builtInManagers.ToList();
        var points = PointsByKind(builtInBackendList, builtInManagerList);

        foreach (var backend in builtInBackendList)
            backends.Add((BackendInfo(backend.AddonId, backend.Kind, true, backend.ContentKinds, backend.CatalogueSupport, points), backend));
        foreach (var manager in builtInManagerList)
            managers.Add((new ServicePointInfo(manager.AddonId, manager.Kind, points[(manager.AddonId, manager.Kind)], [.. manager.ContentKinds], true, []), manager));
        foreach (var addon in addons.Addons)
        {
            foreach (var read in addon.Named.RequestBackends)
            {
                var backend = new GuardedRequestBackend(addon, read.Kind, read.BackendType, read.ContentKinds, read.CatalogueSupport,
                    read.SupportsAdvancedOptions, calls);
                backends.Add((BackendInfo(addon.Id, read.Kind, false, backend.ContentKinds, backend.CatalogueSupport, points), backend));
            }
            foreach (var read in addon.Named.MediaManagers)
            {
                var manager = new GuardedMediaManager(addon, read.Kind, read.ManagerType, read.ContentKinds, read.ActionKinds, calls);
                managers.Add((new ServicePointInfo(addon.Id, read.Kind, points[(addon.Id, read.Kind)], [.. manager.ContentKinds], false, []), manager));
            }
        }

        backendRegistry.Freeze([.. backends.Select(b => b.Info)]);
        managerRegistry.Freeze([.. managers.Select(m => m.Info)]);
        _backends = backends.ToDictionary(b => (b.Info.AddonId, b.Info.Kind), b => b.Backend);
        _managers = managers.ToDictionary(m => (m.Info.AddonId, m.Info.Kind), m => m.Manager);
    }

    public IRequestBackend? For(string addonId, string kind) => Lookup(Volatile.Read(ref _backends), "request backends", addonId, kind);

    IMediaManager? IMediaManagers.For(string addonId, string kind) => Lookup(Volatile.Read(ref _managers), "media managers", addonId, kind);

    ServiceRecord IMediaManagers.Record(ExternalService row) => ServiceRecords.Of(row);

    private static T? Lookup<T>(IReadOnlyDictionary<(string, string), T>? map, string what, string addonId, string kind) where T : class
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(kind);
        return (map ?? throw new InvalidOperationException($"The {what} are read before start step 8a froze them.")).GetValueOrDefault((addonId, kind));
    }

    /// <summary>Every point an addon (or built-in addon id) registers per kind at this start, in canonical order.</summary>
    private Dictionary<(string AddonId, string Kind), IReadOnlyList<string>> PointsByKind(
        IReadOnlyList<IBuiltInRequestBackend> backends, IReadOnlyList<IBuiltInMediaManager> managers)
    {
        var keys = backends.Select(b => (b.AddonId, b.Kind, Point: ServicePoints.RequestBackend))
            .Concat(managers.Select(m => (m.AddonId, m.Kind, Point: ServicePoints.MediaManager)))
            .Concat(addons.Addons.SelectMany(a => a.Named.RequestBackends.Select(r => (AddonId: a.Id, r.Kind, Point: ServicePoints.RequestBackend))))
            .Concat(addons.Addons.SelectMany(a => a.Named.MediaManagers.Select(r => (AddonId: a.Id, r.Kind, Point: ServicePoints.MediaManager))));
        return keys.GroupBy(k => (k.AddonId, k.Kind))
            .ToDictionary(g => g.Key, g =>
            {
                var registered = g.Select(k => k.Point).ToHashSet(StringComparer.Ordinal);
                return (IReadOnlyList<string>)[.. ServicePoints.All.Where(registered.Contains)];
            });
    }

    private static ServicePointInfo BackendInfo(string addonId, string kind, bool builtIn, IReadOnlyList<string> contentKinds,
        IReadOnlyList<RequestCatalogueSupport> support, Dictionary<(string, string), IReadOnlyList<string>> points) =>
        new(addonId, kind, points[(addonId, kind)], [.. contentKinds], builtIn,
            [.. support.Select(s => new ServiceCatalogueSupport(s.ContentKind, [.. s.ProviderIds], [.. s.AlternateProviderIds], [.. s.RequiredAlternateProviderIds]))]);
}
