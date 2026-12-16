using Microsoft.EntityFrameworkCore;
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
/// The answer of <c>getHome</c> for a viewer, built with the same hubs, limit and card query as
/// <see cref="HomeEndpoints"/>.
/// </summary>
public sealed class HomeHubReader(ItemService items, IEnumerable<IHomeHub> hubs, IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    public async Task<HomeView> ReadAsync(ItemViewer viewer, int seed, Guid? libraryId, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var home = new HomeContext(time.GetUtcNow(), HomeEndpoints.HubLimit, seed, libraryId, language);
        var results = new List<HomeHubResult>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var hub in hubs.OrderBy(h => h.Order))
                results.AddRange(await hub.GetAsync(db, viewer, home, cancellationToken).ConfigureAwait(false));
        }
        var cards = (await items.CardsAsync(viewer, [.. results.SelectMany(r => r.ItemIds)], cancellationToken).ConfigureAwait(false)).ToDictionary(c => c.Id);
        return new HomeView([.. results
            .Select(r => new HomeHubView(r.Key, r.LibraryId, [.. r.ItemIds.Distinct().Where(cards.ContainsKey).Select(id => cards[id])], r.Mode, r.Title))
            .Where(h => h.Items.Count > 0)]);
    }
}
