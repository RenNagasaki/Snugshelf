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
    public bool Serves(string kind) => Kinds.Contains(kind, StringComparer.Ordinal);

    /// <summary>The stored ordering value <c>&lt;id&gt;.&lt;name&gt;</c> of one of <see cref="Orderings"/>.</summary>
    public string OrderingValue(string name) => Id + "." + name;
}

/// <summary>
/// The metadata providers of this start (D169 (4), (8)): built-ins first (<c>nfo</c>, <c>tmdb</c>), then addon providers by
/// addon id and registration order. Frozen once right after start step 8a; every member throws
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

    /// <summary>The identity keys of <see cref="EffectiveList"/> in list order, each once.</summary>
    IReadOnlyList<string> IdentityKeys(string libraryType, JsonObject? settings);

    /// <summary>
    /// The episode ordering of a series without a stored value: the first ordering of the first provider of
    /// <see cref="EffectiveList"/> that reports one, else <see cref="EpisodeOrderingRules.File"/>; independent of activity.
    /// </summary>
    string DefaultOrdering(string libraryType, JsonObject? settings);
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

    public IReadOnlyList<MetadataProviderInfo> EffectiveList(string libraryType, JsonObject? settings)
    {
        ArgumentNullException.ThrowIfNull(libraryType);
        var state = State;
        if (libraryTypes.Find(libraryType) is not { } type)
            return [];
        var kinds = type.Kinds.Select(k => k.Kind.Value).ToHashSet(StringComparer.Ordinal);
        var ids = CoreLibrarySettings.ReadProviders(settings) ?? type.DefaultMetadataProviders;
        var result = new List<MetadataProviderInfo>();
        foreach (var id in ids.Distinct(StringComparer.Ordinal))
        {
            if (state.ById.GetValueOrDefault(id) is { } provider && provider.Kinds.Any(kinds.Contains))
                result.Add(provider);
        }
        return result;
    }

    public IReadOnlyList<string> IdentityKeys(string libraryType, JsonObject? settings) =>
        [.. EffectiveList(libraryType, settings).SelectMany(p => p.IdentityKeys).Distinct(StringComparer.Ordinal)];

    public string DefaultOrdering(string libraryType, JsonObject? settings) =>
        EffectiveList(libraryType, settings).FirstOrDefault(p => p.Orderings.Count > 0) is { } provider
            ? provider.OrderingValue(provider.Orderings[0])
            : EpisodeOrderingRules.File;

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

    private sealed record Frozen(IReadOnlyList<MetadataProviderInfo> Providers, IReadOnlyDictionary<string, MetadataProviderInfo> ById);
}
