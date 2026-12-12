using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// <c>GET /items/{id}/extras</c> (D155 (11)): what the detail page of a library movie or show takes from TMDB through its TMDB
/// id. <see cref="Trailers"/> ranked like the Discover detail page (viewer's trailer languages, official, newest, at most 10),
/// <see cref="Gallery"/> signed like Discover, <see cref="Rating"/> 0 to 100 and <see cref="VoteCount"/> from TMDB.
/// </summary>
public sealed record ItemExtrasView(IReadOnlyList<DiscoverVideoView> Trailers, IReadOnlyList<DiscoverImageView> Gallery, int? Rating, int VoteCount)
{
    public static ItemExtrasView Empty { get; } = new([], [], null, 0);
}

/// <summary>
/// Extras of library items: empty for seasons and episodes, without a TMDB id, without a TMDB key or when TMDB fails (logged),
/// never an error; <c>null</c> only for an item the viewer cannot see. TMDB answers come from <see cref="ITitleDetailsCache"/>,
/// shared with the Discover detail page.
/// </summary>
public sealed partial class ItemExtrasService(
    IDbContextFactory<SnugshelfDbContext> contexts, ITmdbClientProvider tmdb, ITitleDetailsCache detailsCache, CandidatePosters posters,
    ILogger<ItemExtrasService> logger)
{
    public async Task<ItemExtrasView?> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == id)
            .Select(i => new { i.Kind, TmdbId = db.ExternalIds.Where(e => e.ItemId == i.Id && e.Provider == "tmdb").Select(e => e.Value).FirstOrDefault() })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return null;
        var kind = item.Kind switch { ItemKind.Movie => DiscoverKind.Movie, ItemKind.Show => DiscoverKind.Show, _ => (DiscoverKind?)null };
        if (kind is null || !DiscoverService.IsTmdbId(item.TmdbId) || tmdb.Client is not { } client)
            return ItemExtrasView.Empty;
        var tmdbId = item.TmdbId!.Trim();
        var (language, trailerLanguages) = await ViewerLanguages.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        TmdbTitleDetails? details;
        try
        {
            details = await detailsCache.GetAsync(client, kind.Value, tmdbId, language, DiscoverService.RegionOf(language), trailerLanguages, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TmdbUnavailableException e)
        {
            LogTmdbFailed(logger, e, id);
            return ItemExtrasView.Empty;
        }
        if (details is null)
            return ItemExtrasView.Empty;
        var generation = await TokenGenerations.OfAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return new ItemExtrasView(
            [.. TrailerLanguages.Rank(details, trailerLanguages).Select(DiscoverVideoView.Of)],
            DiscoverService.GalleryOf(details, (path, imageKind, size) => posters.DiscoverUrlFor(viewer.UserId, generation, path, imageKind, size)),
            details.Rating,
            details.VoteCount);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "TMDB extras of item {ItemId} are unavailable, the detail page shows none.")]
    private static partial void LogTmdbFailed(ILogger logger, Exception exception, Guid itemId);
}
