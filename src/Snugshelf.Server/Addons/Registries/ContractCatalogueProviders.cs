using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The one host adapter of contract catalogue providers (D169 (3)): freezes <see cref="CatalogueProviderRegistry"/> right
/// after the metadata providers (built-ins in registration order, then addon providers by addon id and registration
/// order) and serves the providers as contract instances. A built-in runs unguarded; an addon provider is wrapped per
/// call (<see cref="AddonProviderCalls"/>, <see cref="ListTimeout"/> per list page, <see cref="AiredTimeout"/> for aired
/// entries, <see cref="RequestTimeout"/> otherwise).
/// </summary>
public sealed class ContractCatalogueProviders(
    IEnumerable<IBuiltInCatalogueProvider> builtIns,
    AddonRegistry addons,
    CatalogueProviderRegistry registry,
    AddonProviderCalls calls) : ICatalogueProviders
{
    public static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan AiredTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private IReadOnlyDictionary<string, ICatalogueProvider>? _byId;

    public void Freeze()
    {
        var infos = new List<CatalogueProviderInfo>();
        var byId = new Dictionary<string, ICatalogueProvider>(StringComparer.Ordinal);
        foreach (var provider in builtIns)
        {
            infos.Add(new CatalogueProviderInfo(provider.Id, null, provider.IsValidKey));
            if (!byId.TryAdd(provider.Id, provider))
                throw new InvalidOperationException($"Catalogue provider '{provider.Id}' is registered twice.");
        }
        foreach (var (addon, provider) in addons.CatalogueProviders)
        {
            var guarded = new GuardedCatalogueProvider(addon, provider, calls);
            infos.Add(new CatalogueProviderInfo(provider.Id, addon.Id, guarded.IsValidKey));
            if (!byId.TryAdd(provider.Id, guarded))
                throw new InvalidOperationException($"Catalogue provider '{provider.Id}' of addon {addon.Id} is registered twice.");
        }
        registry.Freeze(infos);
        _byId = byId;
    }

    public ICatalogueProvider? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var byId = Volatile.Read(ref _byId) ?? throw new InvalidOperationException("The catalogue providers are read before start step 8a froze them.");
        return byId.GetValueOrDefault(id);
    }

    private sealed class GuardedCatalogueProvider(LoadedAddon addon, AddonCatalogueProvider provider, AddonProviderCalls calls) : ICatalogueProvider
    {
        private readonly IProviderImages? _images = provider.ImageSizes.Count == 0
            ? null
            : new GuardedProviderImages(provider.ImageSizes, (key, size, ct) => calls.CallAsync<ICatalogueProvider, byte[]?>(addon, provider.ProviderType,
                $"images of catalogue provider '{provider.Id}'", RequestTimeout, (p, token) => p.Images is { } images ? images.GetAsync(key, size, token) : Task.FromResult<byte[]?>(null), ct));

        public bool IsActive => calls.Run<ICatalogueProvider, bool>(addon, provider.ProviderType, What("IsActive"), p => p.IsActive, false);

        public IReadOnlyList<CatalogueList> Lists => provider.Lists;

        public string? AttributionLabelKey => provider.AttributionLabelKey;

        public IProviderImages? Images => _images;

        public bool IsValidKey(string key) =>
            calls.Run<ICatalogueProvider, bool>(addon, provider.ProviderType, What("IsValidKey"), p => p.IsValidKey(key), false);

        public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken) =>
            Call(What("list " + query.ListKey), ListTimeout, (p, ct) => p.ListAsync(query, ct), cancellationToken);

        public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) =>
            Call(What("title"), RequestTimeout, (p, ct) => p.GetTitleAsync(query, ct), cancellationToken);

        public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken) =>
            Call(What("title details"), RequestTimeout, (p, ct) => p.GetTitleDetailsAsync(query, ct), cancellationToken);

        public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) =>
            Call(What("person"), RequestTimeout, (p, ct) => p.GetPersonAsync(personKey, language, ct), cancellationToken);

        public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
            Call(What("person titles"), RequestTimeout, (p, ct) => p.GetPersonTitlesAsync(personKey, language, ct), cancellationToken);

        public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) =>
            Call(What("similar titles"), RequestTimeout, (p, ct) => p.GetSimilarAsync(query, ct), cancellationToken);

        public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken) =>
            Call(What("aired episodes"), AiredTimeout, (p, ct) => p.GetAiredEpisodesAsync(query, ct), cancellationToken);

        public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken) =>
            Call(What("exact search"), RequestTimeout, (p, ct) => p.SearchExactAsync(search, ct), cancellationToken);

        private Task<T> Call<T>(string what, TimeSpan timeout, Func<ICatalogueProvider, CancellationToken, Task<T>> call, CancellationToken cancellationToken) =>
            calls.CallAsync(addon, provider.ProviderType, what, timeout, call, cancellationToken);

        private string What(string member) => $"{member} of catalogue provider '{provider.Id}'";
    }
}
