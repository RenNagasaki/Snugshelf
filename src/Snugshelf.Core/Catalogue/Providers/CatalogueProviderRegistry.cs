using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Core.Catalogue.Providers;

/// <summary>
/// A registered catalogue provider as Core and Data see it (contract 1.4.0, D169 (16)): id, owning addon (<c>null</c>
/// for a built-in) and its key rule (the host guards an addon's rule; a throwing rule refuses the key).
/// </summary>
public sealed class CatalogueProviderInfo(string id, string? addonId, Func<string, bool> isValidKey)
{
    public string Id { get; } = id ?? throw new ArgumentNullException(nameof(id));

    public string? AddonId { get; } = addonId;

    public bool IsValidKey(string key) => key is not null && isValidKey(key);
}

/// <summary>
/// The catalogue providers of this start (D169 (5), (10), (12)): built-ins first, then addon providers by addon id and
/// registration order. Frozen once right after start step 8a; every member throws <see cref="InvalidOperationException"/>
/// before that. Whether a provider counts right now is asked per <see cref="ProviderSnapshot"/>.
/// </summary>
public interface ICatalogueProviderRegistry
{
    bool IsFrozen { get; }

    IReadOnlyList<CatalogueProviderInfo> All { get; }

    CatalogueProviderInfo? Find(string id);

    /// <summary>The registered providers active in <paramref name="snapshot"/>, in registry order.</summary>
    IReadOnlyList<CatalogueProviderInfo> Active(ProviderSnapshot snapshot);

    /// <summary>At least one catalogue provider is active (ADDONS.md 9.2: without one Discover is off).</summary>
    bool AnyActive(ProviderSnapshot snapshot);

    /// <summary>
    /// How a title id from a client is answered: <see cref="CatalogueTitleCheck.Invalid"/> for a malformed id or a key its
    /// registered provider refuses, <see cref="CatalogueTitleCheck.NotServed"/> for a provider not registered at this start.
    /// </summary>
    CatalogueTitleCheck CheckTitle(CatalogueId id);

    /// <summary>A registered provider serves this id (<see cref="CheckTitle"/> is <see cref="CatalogueTitleCheck.Served"/>), active or not.</summary>
    bool ServesTitle(CatalogueId id);

    /// <summary>
    /// The catalogue id of an item (D169 (10)): its external id of the first registered catalogue provider (registry
    /// order) it has a valid id of, independent of activity; <c>null</c> without one.
    /// </summary>
    CatalogueId? CatalogueIdOf(IEnumerable<KeyValuePair<string, string>> externalIds);
}

/// <summary>The one <see cref="ICatalogueProviderRegistry"/>, a singleton the host freezes after loading the addons.</summary>
public sealed class CatalogueProviderRegistry : ICatalogueProviderRegistry
{
    private Frozen? _frozen;

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<CatalogueProviderInfo> All => State.Providers;

    public CatalogueProviderInfo? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return State.ById.GetValueOrDefault(id);
    }

    public IReadOnlyList<CatalogueProviderInfo> Active(ProviderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. State.Providers.Where(p => snapshot.IsCatalogueActive(p.Id))];
    }

    public bool AnyActive(ProviderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return State.Providers.Any(p => snapshot.IsCatalogueActive(p.Id));
    }

    public CatalogueTitleCheck CheckTitle(CatalogueId id)
    {
        var state = State;
        if (id.Provider is null)
            return CatalogueTitleCheck.Invalid;
        if (state.ById.GetValueOrDefault(id.Provider) is not { } provider)
            return CatalogueTitleCheck.NotServed;
        return provider.IsValidKey(id.Key) ? CatalogueTitleCheck.Served : CatalogueTitleCheck.Invalid;
    }

    public bool ServesTitle(CatalogueId id) => CheckTitle(id) == CatalogueTitleCheck.Served;

    public CatalogueId? CatalogueIdOf(IEnumerable<KeyValuePair<string, string>> externalIds)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var state = State;
        var ids = externalIds.ToList();
        foreach (var provider in state.Providers)
        {
            foreach (var (key, value) in ids)
            {
                if (key == provider.Id && provider.IsValidKey(value) && CatalogueId.TryCreate(key, value, out var id))
                    return id;
            }
        }
        return null;
    }

    /// <summary>Fixes the providers of this start; throws for an id registered twice and when called twice.</summary>
    public void Freeze(IReadOnlyList<CatalogueProviderInfo> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var byId = new Dictionary<string, CatalogueProviderInfo>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            if (!byId.TryAdd(provider.Id, provider))
                throw new InvalidOperationException($"Catalogue provider '{provider.Id}' is registered twice.");
        }
        if (Interlocked.CompareExchange(ref _frozen, new Frozen([.. providers], byId), null) is not null)
            throw new InvalidOperationException("The catalogue providers are frozen already.");
    }

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException("The catalogue providers are read before start step 8a froze them.");

    private sealed record Frozen(IReadOnlyList<CatalogueProviderInfo> Providers, IReadOnlyDictionary<string, CatalogueProviderInfo> ById);
}
