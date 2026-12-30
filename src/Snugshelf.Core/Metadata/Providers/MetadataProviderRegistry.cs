using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Metadata.Providers;

/// <summary>
/// A registered metadata provider as Core and Data see it (contract 1.4.0, D169 (16)): id, owning addon (<c>null</c> for
/// a built-in), the item kinds it serves, its identity keys, the local names of its episode orderings and whether it
/// searches. Fixed for the start; whether it is active is asked per <see cref="ProviderSnapshot"/>.
/// </summary>
public sealed record MetadataProviderInfo(
    string Id,
    string? AddonId,
    IReadOnlyList<string> Kinds,
    IReadOnlyList<string> IdentityKeys,
    IReadOnlyList<string> Orderings,
    bool SupportsSearch)
{
    /// <summary>Whether the provider ships with the server: a built-in, or one of a first-party addon (the host says so).</summary>
    public bool FirstParty { get; init; } = AddonId is null;

    public bool Serves(string kind) => Kinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>The stored ordering value <c>&lt;id&gt;.&lt;name&gt;</c> of one of <see cref="Orderings"/>.</summary>
    public string OrderingValue(string name) => Id + "." + name;
}

/// <summary>
/// The metadata providers of this start (D169 (4), (8)): built-ins first (production has none), then addon
/// providers in load order (first-party addons first). Frozen once right after start step 8a; every member throws
/// <see cref="InvalidOperationException"/> before that, so a consumer reads it on use, never in a constructor.
/// </summary>
public interface IMetadataProviderRegistry
{
    bool IsFrozen { get; }

    IReadOnlyList<MetadataProviderInfo> All { get; }

    MetadataProviderInfo? Find(string id);

    /// <summary>The registered providers active in <paramref name="snapshot"/>, in registry order.</summary>
    IReadOnlyList<MetadataProviderInfo> Active(ProviderSnapshot snapshot);

    /// <summary>
    /// The library's provider list (setting <c>MetadataProviders</c>, absent = the type's default), reduced to the
    /// registered providers that serve a kind of the type, in list order. Activity is the caller's (one snapshot per call).
    /// </summary>
    IReadOnlyList<MetadataProviderInfo> EffectiveList(string libraryType, JsonObject? settings);

    /// <summary>
    /// The reserved providers the library's list names that are not registered at this start, in list order; none for a
    /// type without content kinds, whose items they never serve.
    /// </summary>
    IReadOnlyList<ReservedProvider> AbsentReserved(string libraryType, JsonObject? settings);

    /// <summary>
    /// The identity keys of the listed providers (<see cref="EffectiveList"/> and <see cref="AbsentReserved"/>) in list
    /// order, each once.
    /// </summary>
    IReadOnlyList<string> IdentityKeys(string libraryType, JsonObject? settings);

    /// <summary>
    /// The episode ordering of a series without a stored value: the first ordering of the first listed provider
    /// (<see cref="EffectiveList"/> and <see cref="AbsentReserved"/>) that has one, else
    /// <see cref="EpisodeOrderingRules.File"/>; independent of activity.
    /// </summary>
    string DefaultOrdering(string libraryType, JsonObject? settings);

    /// <summary>
    /// Every identity key of this start, each once: those of the reserved providers that are not registered, which lead
    /// the registry order when they are, then those of <see cref="All"/> in order.
    /// </summary>
    IReadOnlyList<string> KeyOrder { get; }
}

/// <summary>Library overloads of <see cref="IMetadataProviderRegistry"/>.</summary>
public static class MetadataProviderRegistryExtensions
{
    public static IReadOnlyList<MetadataProviderInfo> EffectiveList(this IMetadataProviderRegistry registry, Library library)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(library);
        return registry.EffectiveList(library.Type, CoreLibrarySettings.Parse(library.Settings));
    }

    public static IReadOnlyList<string> IdentityKeys(this IMetadataProviderRegistry registry, Library library)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(library);
        return registry.IdentityKeys(library.Type, CoreLibrarySettings.Parse(library.Settings));
    }

    public static IReadOnlyList<ReservedProvider> AbsentReserved(this IMetadataProviderRegistry registry, Library library)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(library);
        return registry.AbsentReserved(library.Type, CoreLibrarySettings.Parse(library.Settings));
    }

    public static string DefaultOrdering(this IMetadataProviderRegistry registry, Library library)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(library);
        return registry.DefaultOrdering(library.Type, CoreLibrarySettings.Parse(library.Settings));
    }
}

/// <summary>The one <see cref="IMetadataProviderRegistry"/>, a singleton the host freezes after loading the addons.</summary>
public sealed class MetadataProviderRegistry(ILibraryTypeRegistry libraryTypes) : IMetadataProviderRegistry
{
    private Frozen? _frozen;

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<MetadataProviderInfo> All => State.Providers;

    public MetadataProviderInfo? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return State.ById.GetValueOrDefault(id);
    }

    public IReadOnlyList<MetadataProviderInfo> Active(ProviderSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. State.Providers.Where(p => snapshot.IsMetadataActive(p.Id))];
    }

    public IReadOnlyList<MetadataProviderInfo> EffectiveList(string libraryType, JsonObject? settings) =>
        [.. ListOf(libraryType, settings).Select(l => l.Registered).OfType<MetadataProviderInfo>()];

    public IReadOnlyList<ReservedProvider> AbsentReserved(string libraryType, JsonObject? settings) =>
        [.. ListOf(libraryType, settings).Select(l => l.Absent).OfType<ReservedProvider>()];

    private List<Listed> ListOf(string libraryType, JsonObject? settings)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        var state = State;
        if (libraryTypes.Find(libraryType) is not { } type)
            return [];
        var kinds = type.Kinds.Select(k => k.Kind.Value).ToHashSet(StringComparer.Ordinal);
        var ids = CoreLibrarySettings.ReadProviders(settings) ?? type.DefaultMetadataProviders;
        var hasContent = type.Kinds.Any(k => k.ContentKind is not null);
        var result = new List<Listed>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            if (state.ById.GetValueOrDefault(id) is { } provider)
            {
                if (provider.Kinds.Any(kinds.Contains))
                    result.Add(new Listed(provider, null));
            }
            else if (hasContent && ReservedProviders.Find(id) is { } absent)
            {
                result.Add(new Listed(null, absent));
            }
        }
        return result;
    }

    public IReadOnlyList<string> IdentityKeys(string libraryType, JsonObject? settings) =>
        [.. ListOf(libraryType, settings).SelectMany(l => l.IdentityKeys).Distinct(StringComparer.Ordinal)];

    public string DefaultOrdering(string libraryType, JsonObject? settings) =>
        ListOf(libraryType, settings).Select(l => l.DefaultOrdering).FirstOrDefault(o => o is not null) ?? EpisodeOrderingRules.File;

    public IReadOnlyList<string> KeyOrder
    {
        get
        {
            var state = State;
            return [.. ReservedProviders.All.Where(p => !state.ById.ContainsKey(p.Id)).SelectMany(p => p.IdentityKeys)
                .Concat(state.Providers.SelectMany(p => p.IdentityKeys)).Distinct(StringComparer.Ordinal)];
        }
    }

    /// <summary>Fixes the providers of this start; throws for an id registered twice and when called twice.</summary>
    public void Freeze(IReadOnlyList<MetadataProviderInfo> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        var byId = new Dictionary<string, MetadataProviderInfo>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            if (!byId.TryAdd(provider.Id, provider))
                throw new InvalidOperationException($"Metadata provider '{provider.Id}' is registered twice.");
        }
        if (Interlocked.CompareExchange(ref _frozen, new Frozen([.. providers], byId), null) is not null)
            throw new InvalidOperationException("The metadata providers are frozen already.");
    }

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException("The metadata providers are read before start step 8a froze them.");

    /// <summary>An entry of a library's provider list: a registered provider or a reserved one that is not registered.</summary>
    private readonly record struct Listed(MetadataProviderInfo? Registered, ReservedProvider? Absent)
    {
        public IReadOnlyList<string> IdentityKeys => Registered?.IdentityKeys ?? Absent?.IdentityKeys ?? [];

        public string? DefaultOrdering => Registered is null ? Absent?.DefaultOrdering
            : Registered.Orderings.Count == 0 ? null : Registered.OrderingValue(Registered.Orderings[0]);
    }

    private sealed record Frozen(IReadOnlyList<MetadataProviderInfo> Providers, IReadOnlyDictionary<string, MetadataProviderInfo> ById);
}
