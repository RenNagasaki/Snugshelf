using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The one host adapter of contract metadata providers (D169 (3)): freezes <see cref="MetadataProviderRegistry"/> right
/// after the library types (built-ins in registration order, then addon providers in load order)
/// and serves the providers as contract instances. A built-in is its own singleton and runs unguarded; an addon
/// provider is wrapped per call (<see cref="AddonProviderCalls"/>, <see cref="RefreshTimeout"/> for match, data and
/// seasons, <see cref="FileTimeout"/> for those of a provider that reads files, <see cref="RequestTimeout"/> for search and images). Library type defaults naming a provider that is not
/// registered or serves none of the type's kinds are logged once at freeze; the registry leaves them out. A kind no library
/// type provides at this start is left out of a provider's kinds, for an addon provider with a warning. Addon providers
/// with an unknown key owner were left out by the loader (<see cref="AddonRegistry.RefusedMetadataProviders"/>); a built-in
/// with one stops the start like the other built-in conflicts.
/// </summary>
public sealed partial class ContractMetadataProviders(
    IEnumerable<IBuiltInMetadataProvider> builtIns,
    IEnumerable<IBuiltInCatalogueProvider> catalogueBuiltIns,
    AddonRegistry addons,
    MetadataProviderRegistry registry,
    ILibraryTypeRegistry libraryTypes,
    AddonProviderCalls calls,
    ILogger<ContractMetadataProviders> logger) : IMetadataProviders
{
    public static readonly TimeSpan RefreshTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private IReadOnlyDictionary<string, IMetadataProvider>? _byId;

    public void Freeze()
    {
        var infos = new List<MetadataProviderInfo>();
        var byId = new Dictionary<string, IMetadataProvider>(StringComparer.Ordinal);
        foreach (var provider in builtIns)
        {
            infos.Add(new MetadataProviderInfo(provider.Id, null, [.. provider.Kinds.Where(IsProvided)], [.. provider.IdentityKeys],
                [.. provider.Orderings.Select(o => o.Name)], provider.SupportsSearch));
            if (!byId.TryAdd(provider.Id, provider))
                throw new InvalidOperationException($"Metadata provider '{provider.Id}' is registered twice.");
        }
        foreach (var (addon, registered) in addons.MetadataProviders)
        {
            foreach (var kind in registered.Kinds.Where(k => !IsProvided(k)))
                LogKindAbsent(logger, addon.Id, registered.Id, kind);
            var provider = registered with { Kinds = [.. registered.Kinds.Where(IsProvided)] };
            infos.Add(new MetadataProviderInfo(provider.Id, addon.Id, provider.Kinds, provider.IdentityKeys,
                [.. provider.Orderings.Select(o => o.Name)], provider.SupportsSearch) { FirstParty = FirstPartyBundleContents.IsFirstPartyId(addon.Id) });
            if (!byId.TryAdd(provider.Id, new GuardedMetadataProvider(addon, provider, calls)))
                throw new InvalidOperationException($"Metadata provider '{provider.Id}' of addon {addon.Id} is registered twice.");
        }
        var owners = byId.Keys.Concat(catalogueBuiltIns.Select(p => p.Id)).Concat(addons.CatalogueProviders.Select(p => p.Provider.Id))
            .Concat(ReservedProviders.All.Select(p => p.Id))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var provider in builtIns)
        {
            var owner = provider.KeyOwner ?? provider.Id;
            if (!owners.Contains(owner))
                throw new InvalidOperationException($"Metadata provider '{provider.Id}' names the key owner '{owner}', which is no provider registered at this start.");
        }
        registry.Freeze(infos);
        _byId = byId;

        foreach (var type in libraryTypes.All)
        {
            var kinds = type.Kinds.Select(k => k.Kind.Value).ToHashSet(StringComparer.Ordinal);
            foreach (var id in type.DefaultMetadataProviders)
            {
                if (registry.Find(id) is not { } info || !info.Kinds.Any(kinds.Contains))
                    LogDefaultDropped(logger, type.LibraryType, id);
            }
        }
    }

    private bool IsProvided(string kind) => ItemKind.TryParse(kind, out var parsed) && libraryTypes.Kinds.Describe(parsed) is not null;

    public IMetadataProvider? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var byId = Volatile.Read(ref _byId) ?? throw new InvalidOperationException("The metadata providers are read before start step 8a froze them.");
        return byId.GetValueOrDefault(id);
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Metadata provider {ProviderId} of addon {AddonId} serves the kind {Kind}, which no library type provides at this start; the provider is inert for it")]
    private static partial void LogKindAbsent(ILogger logger, string addonId, string providerId, string kind);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Library type {LibraryType} names the default metadata provider {ProviderId}, which is not registered or serves none of its kinds; it is left out")]
    private static partial void LogDefaultDropped(ILogger logger, string libraryType, string providerId);

    private sealed class GuardedMetadataProvider(
        LoadedAddon addon, AddonMetadataProvider provider, AddonProviderCalls calls, ICollection<Action>? afterTransaction = null) : IMetadataProvider, IDefersFailureNotices
    {
        private readonly TimeSpan _refreshLimit = provider.ReadsFiles ? FileTimeout : RefreshTimeout;

        private readonly IProviderImages? _images = provider.ImageSizes.Count == 0
            ? null
            : new GuardedProviderImages(provider.ImageSizes, provider.PhotoSize, (key, size, ct) => calls.CallAsync<IMetadataProvider, byte[]?>(addon, provider.ProviderType,
                $"images of metadata provider '{provider.Id}'", RequestTimeout, (p, token) => p.Images is { } images ? images.GetAsync(key, size, token) : Task.FromResult<byte[]?>(null), ct));

        public IMetadataProvider InTransaction(ICollection<Action> afterTransaction) => new GuardedMetadataProvider(addon, provider, calls, afterTransaction);

        public IReadOnlyList<string> Kinds => provider.Kinds;

        public bool IsActive => calls.Run<IMetadataProvider, bool>(addon, provider.ProviderType, What("IsActive"), p => p.IsActive, false);

        public IReadOnlyList<string> IdentityKeys => provider.IdentityKeys;

        public IReadOnlyList<MetadataOrdering> Orderings => provider.Orderings;

        public bool SupportsSearch => provider.SupportsSearch;

        public IProviderImages? Images => _images;

        public bool ReadsFiles => provider.ReadsFiles;

        public string? KeyOwner => provider.KeyOwner;

        public bool IsValidId(string key, string value) =>
            calls.Run<IMetadataProvider, bool>(addon, provider.ProviderType, What("IsValidId"), p => p.IsValidId(key, value), false);

        public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) =>
            Refresh<MetadataMatch?>("match", (p, ct) => p.MatchAsync(query, ct), cancellationToken);

        public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken) =>
            Refresh<MetadataResult?>("data", (p, ct) => p.GetAsync(query, ct), cancellationToken);

        public Task<MetadataSeason?> GetSeasonAsync(MetadataSeasonQuery query, CancellationToken cancellationToken) =>
            Refresh<MetadataSeason?>("season", (p, ct) => p.GetSeasonAsync(query, ct), cancellationToken);

        public Task<MetadataResult?> GetSeasonFromFilesAsync(MetadataQuery query, int seasonNumber, CancellationToken cancellationToken) =>
            Refresh<MetadataResult?>("season from files", (p, ct) => p.GetSeasonFromFilesAsync(query, seasonNumber, ct), cancellationToken);

        public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken) =>
            await calls.CallAsync<IMetadataProvider, IReadOnlyList<MetadataCandidate>?>(addon, provider.ProviderType, What("search"), RequestTimeout,
                async (p, ct) => await p.SearchAsync(search, ct).ConfigureAwait(false), cancellationToken).ConfigureAwait(false) ?? [];

        private Task<T> Refresh<T>(string member, Func<IMetadataProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
            calls.CallAsync(addon, provider.ProviderType, What(member), _refreshLimit, call, afterTransaction, cancellationToken);

        private string What(string member) => $"{member} of metadata provider '{provider.Id}'";
    }
}
