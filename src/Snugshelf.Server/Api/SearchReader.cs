using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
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

/// <summary>The answer of <c>search</c> for a viewer and a valid query, as <see cref="SearchEndpoints"/> builds it.</summary>
public sealed class SearchReader(
    ItemService items, PersonService people, IDbContextFactory<SnugshelfDbContext> contexts, IDatabaseProvider provider, IItemKinds kinds)
{
    public async Task<SearchResult> ReadAsync(ItemViewer viewer, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        List<Guid> topIds;
        List<Guid> episodeIds;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var index = provider.CreateSearchIndex();
            topIds = await ItemSearch.FindAsync(db, index, kinds, viewer, query, limit, episodes: false, cancellationToken).ConfigureAwait(false);
            episodeIds = await ItemSearch.FindAsync(db, index, kinds, viewer, query, limit, episodes: true, cancellationToken).ConfigureAwait(false);
        }
        return new SearchResult(
            await items.CardsAsync(viewer, topIds, cancellationToken).ConfigureAwait(false),
            await items.CardsAsync(viewer, episodeIds, cancellationToken).ConfigureAwait(false),
            await people.SearchAsync(viewer, query, limit, cancellationToken).ConfigureAwait(false));
    }
}
