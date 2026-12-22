using System.Diagnostics.CodeAnalysis;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.Registries;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The one host adapter of import sources (decision 12): freezes <see cref="ImportSourceRegistry"/> in start step 8a right
/// after the request backends and media managers (built-ins in registration order, then addon sources by addon id and
/// registration order, typed <c>&lt;addonId&gt;:&lt;name&gt;</c>) and serves the handles. A built-in runs unwrapped; an
/// addon's source and capabilities run through <see cref="GuardedImportSource"/> and its siblings. A type registered twice
/// stops the start.
/// </summary>
public sealed class ContractImportSources(
    IEnumerable<IBuiltInImportSource> builtIns,
    AddonRegistry addons,
    ImportSourceRegistry registry,
    AddonImportCalls calls) : IImportSources
{
    private IReadOnlyDictionary<string, ImportSourceHandle>? _handles;

    public void Freeze()
    {
        var handles = new List<ImportSourceHandle>();
        foreach (var builtIn in builtIns.Where(b => b.Enabled))
        {
            var info = new ImportSourceTypeInfo(builtIn.AddonId, builtIn.Type, true,
                ImportSourceCapabilities.Of(builtIn.Watchlists is not null, builtIn.AccountProfiles is not null, builtIn.SelfImport is not null));
            handles.Add(ContractImportSourceAdapter.Handle(info, builtIn.Source, builtIn.Watchlists, builtIn.AccountProfiles, builtIn.SelfImport));
        }
        foreach (var addon in addons.Addons)
        {
            foreach (var read in addon.Named.ImportSources)
            {
                var info = new ImportSourceTypeInfo(addon.Id, TypeOf(addon.Id, read.Name), false,
                    ImportSourceCapabilities.Of(read.WatchlistsType is not null, read.AccountProfilesType is not null, read.SelfImportType is not null));
                handles.Add(ContractImportSourceAdapter.Handle(info,
                    new GuardedImportSource(addon, read.Name, read.SourceType, calls),
                    read.WatchlistsType is { } watchlists ? new GuardedImportWatchlists(addon, read.Name, watchlists, calls) : null,
                    read.AccountProfilesType is { } profiles ? new GuardedImportAccountProfiles(addon, read.Name, profiles, calls) : null,
                    read.SelfImportType is { } selfImport ? new GuardedImportSelfImport(addon, read.Name, selfImport, calls) : null));
            }
        }

        registry.Freeze([.. handles.Select(h => h.Info)]);
        Volatile.Write(ref _handles, handles.ToDictionary(h => h.Type, StringComparer.Ordinal));
    }

    /// <summary>The stored type of an addon import source.</summary>
    public static string TypeOf(string addonId, string name) => addonId + ":" + name;

    public IReadOnlyList<string> Types(ImportSourceSnapshot snapshot)
    {
        _ = Handles;
        return [.. registry.Available(snapshot).Select(i => i.Type)];
    }

    public bool TryGet(string type, ImportSourceSnapshot snapshot, [NotNullWhen(true)] out ImportSourceHandle? handle)
    {
        ArgumentNullException.ThrowIfNull(type);
        var handles = Handles;
        handle = registry.AvailableFor(snapshot, type) is not null ? handles.GetValueOrDefault(type) : null;
        return handle is not null;
    }

    private IReadOnlyDictionary<string, ImportSourceHandle> Handles =>
        Volatile.Read(ref _handles) ?? throw new InvalidOperationException("The import sources are read before start step 8a froze them.");
}

/// <summary>
/// ADDONS.md 9.2 for import sources: an addon serves its import sources while it is loaded, enabled now and lists
/// <c>importSources</c> in <c>contributes</c> (one <see cref="IAddonAvailability"/> read per snapshot). Built-ins always
/// count (<see cref="IImportSourceRegistry.Available"/>).
/// </summary>
public sealed class ContractImportSourceSnapshots(AddonRegistry registry, IAddonAvailability availability) : IImportSourceSnapshots
{
    private static readonly string[] Keys = [AddonContributes.ImportSources];

    public async Task<ImportSourceSnapshot> TakeAsync(CancellationToken cancellationToken)
    {
        var addons = await availability.SnapshotAsync(Keys, cancellationToken).ConfigureAwait(false);
        return new ImportSourceSnapshot(
            registry.Addons.Where(a => addons.Has(a.Id, AddonContributes.ImportSources)).Select(a => a.Id).ToHashSet(StringComparer.Ordinal));
    }
}
