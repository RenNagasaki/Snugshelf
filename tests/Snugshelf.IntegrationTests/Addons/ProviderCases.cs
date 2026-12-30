using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Providers;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// What <see cref="ProviderCaseAddon"/> registers, read from <c>providers.json</c> in its addon folder: up to two metadata
/// and two catalogue providers, optionally the library type <c>comics</c>.
/// </summary>
public sealed record ProviderCaseSpec(
    IReadOnlyList<MetadataSpec>? Metadata = null,
    IReadOnlyList<CatalogueSpec>? Catalogue = null,
    bool Comics = false)
{
    public const string FileName = "providers.json";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

public sealed record MetadataSpec(
    string Id,
    IReadOnlyList<string>? Kinds = null,
    IReadOnlyList<string>? IdentityKeys = null,
    IReadOnlyList<MetadataOrdering>? Orderings = null,
    IReadOnlyList<string>? ImageSizes = null,
    bool Throws = false,
    string? KeyOwner = null,
    string? PhotoSize = null,
    bool ReadsFiles = false,
    string? Failure = null,
    int FailsFrom = 1);

/// <summary>How <c>GetAsync</c> of a <see cref="MetadataSpec"/> fails from its call <see cref="MetadataSpec.FailsFrom"/> on.</summary>
public static class CaseFailures
{
    public const string Outage = "outage";
    public const string Throws = "throws";

    /// <summary>Never answers and ignores its cancellation; search too.</summary>
    public const string Hangs = "hangs";
}

/// <summary>The <c>GetAsync</c> calls of a case addon, a singleton of the addon.</summary>
public sealed class CaseCalls
{
    private int _calls;

    public int Next() => Interlocked.Increment(ref _calls);
}

public sealed record CatalogueSpec(
    string Id,
    IReadOnlyList<CatalogueList>? Lists = null,
    string? Attribution = null,
    IReadOnlyList<string>? ImageSizes = null,
    string? PhotoSize = null);

public sealed class ProviderCaseAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        var spec = JsonSerializer.Deserialize<ProviderCaseSpec>(
            File.ReadAllText(Path.Combine(builder.Context.Folder, ProviderCaseSpec.FileName)), ProviderCaseSpec.Json)!;
        builder.Services.AddSingleton(spec);
        builder.Services.AddSingleton<CaseCalls>();
        if (spec.Comics)
            builder.AddLibraryType<ComicsType>("comics");
        var metadata = spec.Metadata ?? [];
        if (metadata.Count > 0)
            builder.AddMetadataProvider<CaseMetadataProvider<First>>(metadata[0].Id);
        if (metadata.Count > 1)
            builder.AddMetadataProvider<CaseMetadataProvider<Second>>(metadata[1].Id);
        var catalogue = spec.Catalogue ?? [];
        if (catalogue.Count > 0)
            builder.AddCatalogueProvider<CaseCatalogueProvider<First>>(catalogue[0].Id);
        if (catalogue.Count > 1)
            builder.AddCatalogueProvider<CaseCatalogueProvider<Second>>(catalogue[1].Id);
    }
}

public sealed class First;

public sealed class Second;

public sealed class CaseImages(IReadOnlyList<string> sizes, string? photoSize) : IProviderImages
{
    public IReadOnlyList<string> Sizes => sizes;

    public string? PhotoSize => photoSize;

    public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
}

public sealed class CaseMetadataProvider<TSlot>(ProviderCaseSpec spec, CaseCalls calls) : IMetadataProvider
{
    private readonly MetadataSpec _spec = spec.Metadata![typeof(TSlot) == typeof(First) ? 0 : 1];

    public IReadOnlyList<string> Kinds => _spec.Throws ? throw new InvalidOperationException("the kinds are not ready.") : _spec.Kinds ?? ["movie"];

    public IReadOnlyList<string> IdentityKeys => _spec.IdentityKeys ?? [];

    public IReadOnlyList<MetadataOrdering> Orderings => _spec.Orderings ?? [];

    public IProviderImages? Images => _spec.ImageSizes is { } sizes ? new CaseImages(sizes, _spec.PhotoSize) : null;

    public string? KeyOwner => _spec.KeyOwner;

    public bool ReadsFiles => _spec.ReadsFiles;

    public Task<MetadataMatch?> MatchAsync(MetadataQuery query, CancellationToken cancellationToken) => Task.FromResult<MetadataMatch?>(null);

    public Task<MetadataResult?> GetAsync(MetadataQuery query, CancellationToken cancellationToken)
    {
        if (calls.Next() < _spec.FailsFrom)
            return Task.FromResult<MetadataResult?>(null);
        return _spec.Failure switch
        {
            CaseFailures.Outage => throw new ProviderUnavailableException("The case provider is switched to an outage."),
            CaseFailures.Throws => throw new InvalidOperationException("The case provider is switched to fail."),
            CaseFailures.Hangs => new TaskCompletionSource<MetadataResult?>().Task,
            _ => Task.FromResult<MetadataResult?>(null),
        };
    }

    public Task<IReadOnlyList<MetadataCandidate>> SearchAsync(MetadataSearch search, CancellationToken cancellationToken) =>
        _spec.Failure == CaseFailures.Hangs
            ? new TaskCompletionSource<IReadOnlyList<MetadataCandidate>>().Task
            : Task.FromResult<IReadOnlyList<MetadataCandidate>>([]);
}

public sealed class CaseCatalogueProvider<TSlot>(ProviderCaseSpec spec) : ICatalogueProvider
{
    private readonly CatalogueSpec _spec = spec.Catalogue![typeof(TSlot) == typeof(First) ? 0 : 1];

    public IReadOnlyList<CatalogueList> Lists => _spec.Lists ?? [];

    public string? AttributionLabelKey => _spec.Attribution;

    public IProviderImages? Images => _spec.ImageSizes is { } sizes ? new CaseImages(sizes, _spec.PhotoSize) : null;

    public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken) => Task.FromResult<CataloguePage?>(null);

    public Task<CatalogueTitleInfo?> GetTitleAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<CatalogueTitleInfo?>(null);

    public Task<CatalogueTitleDetails?> GetTitleDetailsAsync(CatalogueDetailsQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<CatalogueTitleDetails?>(null);

    public Task<CataloguePerson?> GetPersonAsync(string personKey, string language, CancellationToken cancellationToken) =>
        Task.FromResult<CataloguePerson?>(null);

    public Task<IReadOnlyList<CatalogueTitle>?> GetPersonTitlesAsync(string personKey, string language, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CatalogueTitle>?>(null);

    public Task<IReadOnlyList<string>?> GetSimilarAsync(CatalogueTitleQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>?>(null);

    public Task<IReadOnlyList<CatalogueAiredEpisode>?> GetAiredEpisodesAsync(CatalogueAiredQuery query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CatalogueAiredEpisode>?>(null);

    public Task<CatalogueTitle?> SearchExactAsync(CatalogueExactSearch search, CancellationToken cancellationToken) =>
        Task.FromResult<CatalogueTitle?>(null);
}
