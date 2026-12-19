using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Items;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Metadata.Providers;
using Snugshelf.Server.Search;

namespace Snugshelf.Server.Api;

/// <summary>
/// The answer of <c>listRecommendations</c> for a viewer: the visible library item when there is one, else the
/// annotated Discover title, as <see cref="RecommendationEndpoints"/> builds it.
/// </summary>
public sealed class RecommendationReader(ItemService items, DiscoverService discover, IDiscoverTitles titles, RecommendationService recommendations)
{
    private const int MaxParallelTitles = 4;

    public async Task<IReadOnlyList<RecommendationView>> ReadAsync(ItemViewer viewer, Guid? libraryId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var entries = await recommendations.ListAsync(viewer, libraryId, cancellationToken).ConfigureAwait(false);
        var cards = (await items.CardsAsync(viewer, [.. entries.Select(e => e.ItemId).OfType<Guid>()], cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
        var discoverOnly = entries.Where(e => e.ItemId is null).Select(e => (e.Kind, e.CatalogueId)).Distinct().ToList();
        var fetched = new TmdbDiscoverItem?[discoverOnly.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, discoverOnly.Count),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelTitles, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                var (kind, catalogueId) = discoverOnly[index];
                var title = await titles.GetTitleAsync(kind, catalogueId, false, token).ConfigureAwait(false);
                if (title.Value is { } t && TransitionalCatalogue.IsTmdb(catalogueId))
                    fetched[index] = new TmdbDiscoverItem(kind, catalogueId.Key, t.Title, t.Year, t.Overview, t.PosterPath, null);
            }).ConfigureAwait(false);
        var annotated = await discover.AnnotateAsync(viewer, [.. fetched.OfType<TmdbDiscoverItem>()], cancellationToken).ConfigureAwait(false);
        var discoverEntries = annotated.ToDictionary(e => (e.Kind, e.CatalogueId));
        return [.. entries.Select(e => new RecommendationView(
            e.Id, e.From, e.Note, e.CreatedAt, e.Kind, e.CatalogueId,
            e.ItemId is { } id ? cards.GetValueOrDefault(id) : null,
            e.ItemId is null ? discoverEntries.GetValueOrDefault((e.Kind, e.CatalogueId)) : null))];
    }
}
