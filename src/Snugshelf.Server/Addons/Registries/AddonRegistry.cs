using System.Collections.Immutable;
using Microsoft.Extensions.Primitives;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The host registries of the addons loaded in start step 8a (ADDONS.md 3): open while the loader commits addons in
/// <see cref="AddonLoadOrder"/>, sealed before step 15 marks the start complete. Every catalog the core asks (jobs, locks, client events,
/// merge policies, lifecycle callbacks, export parts, steps, hubs, health, endpoints) reads the committed addons here.
/// </summary>
public sealed class AddonRegistry : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _sealed = new();
    private ImmutableArray<LoadedAddon> _addons = [];
    private ImmutableArray<AddonKeyOwnerRefusal> _refused = [];
    private ImmutableDictionary<string, bool> _enabledAtStart = ImmutableDictionary<string, bool>.Empty;
    private int _disposed;

    /// <summary>The loaded addons in <see cref="AddonLoadOrder"/>: first-party addons first, each group by addon id.</summary>
    public IReadOnlyList<LoadedAddon> Addons => _addons;

    public bool IsSealed => _sealed.IsCancellationRequested;

    /// <summary>Fires when the registries are sealed (the addon endpoints appear then).</summary>
    public IChangeToken SealedToken => new CancellationChangeToken(_sealed.Token);

    /// <summary><c>AddonState.Enabled</c> of every row as the loader read it at this start (for <c>restartPending</c>).</summary>
    public IReadOnlyDictionary<string, bool> EnabledAtStart => _enabledAtStart;

    public LoadedAddon? Find(string addonId) => _addons.FirstOrDefault(a => string.Equals(a.Id, addonId, StringComparison.Ordinal));

    /// <summary>The library types of the loaded addons with their owner, in the order of <see cref="Addons"/> and registration order.</summary>
    public IReadOnlyList<(LoadedAddon Addon, AddonLibraryType Type)> LibraryTypes =>
        [.. _addons.SelectMany(a => a.Named.LibraryTypes.Select(t => (a, t)))];

    /// <summary>
    /// The metadata providers of the loaded addons with their owner, in the order of <see cref="Addons"/> and registration order, without the
    /// providers <see cref="RefuseMetadataProviders"/> left out.
    /// </summary>
    public IReadOnlyList<(LoadedAddon Addon, AddonMetadataProvider Provider)> MetadataProviders =>
        [.. _addons.SelectMany(a => a.Named.MetadataProviders.Where(p => !_refused.Any(r => r.AddonId == a.Id && r.ProviderId == p.Id)).Select(p => (a, p)))];

    /// <summary>The addon metadata providers left out because their key owner names no registered provider.</summary>
    public IReadOnlyList<AddonKeyOwnerRefusal> RefusedMetadataProviders => _refused;

    /// <summary>The catalogue providers of the loaded addons with their owner, in the order of <see cref="Addons"/> and registration order.</summary>
    public IReadOnlyList<(LoadedAddon Addon, AddonCatalogueProvider Provider)> CatalogueProviders =>
        [.. _addons.SelectMany(a => a.Named.CatalogueProviders.Select(p => (a, p)))];

    /// <summary>The loaded addon whose named endpoint has the operation id <c>&lt;addonId&gt;:&lt;name&gt;</c>, with the endpoint.</summary>
    public (LoadedAddon Addon, AddonEndpointDescriptor Endpoint)? FindOperation(string operationId)
    {
        ArgumentNullException.ThrowIfNull(operationId);
        foreach (var addon in _addons)
        {
            if (addon.Contributions.Endpoints.FirstOrDefault(e => e.OperationId(addon.Id) == operationId) is { } endpoint)
                return (addon, endpoint);
        }
        return null;
    }

    public void SetEnabledAtStart(IReadOnlyDictionary<string, bool> enabled)
    {
        ArgumentNullException.ThrowIfNull(enabled);
        lock (_gate)
        {
            ThrowIfSealed();
            _enabledAtStart = enabled.ToImmutableDictionary(StringComparer.Ordinal);
        }
    }

    /// <summary>Takes over a fully checked addon; only before <see cref="Seal"/>.</summary>
    public void Commit(LoadedAddon addon)
    {
        ArgumentNullException.ThrowIfNull(addon);
        lock (_gate)
        {
            ThrowIfSealed();
            if (Find(addon.Id) is not null)
                throw new InvalidOperationException($"Addon {addon.Id} is already loaded.");
            _addons = [.. _addons.Add(addon).OrderBy(a => a.Id, AddonLoadOrder.Instance)];
        }
    }

    /// <summary>Leaves the named providers out of <see cref="MetadataProviders"/>; only before <see cref="Seal"/>.</summary>
    public void RefuseMetadataProviders(IReadOnlyList<AddonKeyOwnerRefusal> refusals)
    {
        ArgumentNullException.ThrowIfNull(refusals);
        lock (_gate)
        {
            ThrowIfSealed();
            _refused = _refused.AddRange(refusals);
        }
    }

    public void Seal()
    {
        lock (_gate)
        {
            if (!_sealed.IsCancellationRequested)
                _sealed.Cancel();
        }
    }

    private void ThrowIfSealed()
    {
        if (_sealed.IsCancellationRequested)
            throw new InvalidOperationException("The addon registries are sealed; addons load only in start step 8a.");
    }

    /// <summary>Disposes every loaded addon (idempotent; the shutdown step calls it before the container does).</summary>
    public async ValueTask DisposeAddonsAsync()
    {
        foreach (var addon in _addons)
            await addon.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await DisposeAddonsAsync().ConfigureAwait(false);
        _sealed.Dispose();
    }
}
