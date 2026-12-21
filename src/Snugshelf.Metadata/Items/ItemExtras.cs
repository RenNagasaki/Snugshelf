using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// <c>GET /items/{id}/extras</c> (D155 (11)): what the detail page of a library movie or show takes from the catalogue
/// provider of its catalogue id (D169 (10)). <see cref="Trailers"/> ranked like the Discover detail page (viewer's trailer
/// languages, official, newest, at most 10), <see cref="Gallery"/> signed like Discover, <see cref="Rating"/> 0 to 100 and
/// <see cref="VoteCount"/> from the provider.
/// </summary>
public sealed record ItemExtrasView(IReadOnlyList<DiscoverVideoView> Trailers, IReadOnlyList<DiscoverImageView> Gallery, int? Rating, int VoteCount)
{
    public static ItemExtrasView Empty { get; } = new([], [], null, 0);
}

/// <summary>
/// Extras of library items: empty for seasons and episodes, without a catalogue id, when the provider of that id is not
/// active or when it fails (logged), never an error; <c>null</c> only for an item the viewer cannot see. Provider answers
/// come from <see cref="ITitleDetailsCache"/>, shared with the Discover detail page.
/// </summary>
public sealed partial class ItemExtrasService(
    IDbContextFactory<SnugshelfDbContext> contexts, CatalogueAccess catalogue, ITitleDetailsCache detailsCache, CandidatePosters posters,
    IItemKinds kinds, ILogger<ItemExtrasService> logger)
{
    public async Task<ItemExtrasView?> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == id).Select(i => new { i.Kind }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return null;
        if (kinds.DiscoverKindOf(item.Kind) is not { } kind)
            return ItemExtrasView.Empty;
        var externalIds = await db.ExternalIds.AsNoTracking().Where(e => e.ItemId == id).OrderBy(e => e.Provider).Select(e => new { e.Provider, e.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (catalogue.Registry.CatalogueIdOf(externalIds.Select(e => KeyValuePair.Create(e.Provider, e.Value.Trim()))) is not { } catalogueId)
            return ItemExtrasView.Empty;
        var snapshot = await catalogue.SnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (catalogue.ActiveProvider(snapshot, catalogueId.Provider) is not { } provider)
            return ItemExtrasView.Empty;
        var providerId = catalogueId.Provider;
        var (language, trailerLanguages) = await ViewerLanguages.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        CatalogueTitleDetails? details;
        try
        {
            details = await detailsCache.GetAsync(providerId, provider, new CatalogueDetailsQuery
            {
                Key = catalogueId.Key, ContentKind = CatalogueContent.Of(kind), Language = language,
                RatingCountry = CatalogueContent.RegionOf(language), VideoLanguages = trailerLanguages,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ProviderUnavailableException e)
        {
            LogProviderFailed(logger, e, id);
            return ItemExtrasView.Empty;
        }
        if (details is null)
            return ItemExtrasView.Empty;
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return new ItemExtrasView(
            [.. TrailerLanguages.Rank(details, trailerLanguages).Select(DiscoverVideoView.Of)],
            DiscoverService.GalleryOf(details, (key, imageKind, size) =>
                posters.DiscoverUrlFor(viewer.UserId, generation, providerId, ProviderImageKeys.StoredOf(providerId, key), imageKind, size)),
            details.Title.Rating,
            details.VoteCount);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Catalogue extras of item {ItemId} are unavailable, the detail page shows none.")]
    private static partial void LogProviderFailed(ILogger logger, Exception exception, Guid itemId);
}
