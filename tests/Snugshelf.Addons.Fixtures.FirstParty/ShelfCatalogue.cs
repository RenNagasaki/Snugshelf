using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Fixtures.FirstParty;

/// <summary>
/// The catalogue provider <c>shelfdb</c> with the list <c>arrivals</c> and images, registered only with the file <see cref="Marker"/>
/// in the addon folder. It names no contract member newer than 1.8, so a test can run this assembly as one built for 1.8.
/// </summary>
public sealed class ShelfCatalogue : ICatalogueProvider
{
    public const string Marker = "shelf-catalogue";
    public const string ProviderId = "shelfdb";
    public const string Arrivals = "arrivals";

    public IReadOnlyList<CatalogueList> Lists { get; } =
        [new(Arrivals, Arrivals, CatalogueContentKinds.Movie, [CataloguePlaces.Discover])];

    public IProviderImages? Images { get; } = new ShelfImages();

    internal static void Register(IAddonBuilder builder)
    {
        if (File.Exists(Path.Combine(builder.Context.Folder, Marker)))
            builder.AddCatalogueProvider<ShelfCatalogue>(ProviderId);
    }

    public Task<CataloguePage?> ListAsync(CatalogueListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        return Task.FromResult<CataloguePage?>(query.ListKey == Arrivals
            ? new CataloguePage([new CatalogueTitle("atlas", CatalogueContentKinds.Movie, $"Atlas ({query.Language})", 2020, null, "atlas.png")], query.Page, 1)
            : null);
    }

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

    /// <summary>A 1x1 PNG for the key <c>atlas.png</c> in the first of two sizes, nothing else.</summary>
    private sealed class ShelfImages : IProviderImages
    {
        private static readonly byte[] Png =
            Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");

        public IReadOnlyList<string> Sizes { get; } = ["small", "large"];

        public Task<byte[]?> GetAsync(string key, string size, CancellationToken cancellationToken) =>
            Task.FromResult(key == "atlas.png" && size == "small" ? Png : null);
    }
}
