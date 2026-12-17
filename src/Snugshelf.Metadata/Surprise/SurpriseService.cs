using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Surprise;

/// <summary>
/// "Ueberrasch mich" (<c>GET /surprise</c>, D155): one random visible movie or show matching <see cref="SurpriseFilter"/>.
/// Candidates are the home carousel's (visible movies and shows with a visible episode in the viewer's home libraries,
/// no clips or YouTube libraries); genre and unwatched use the grid filter (<see cref="ItemQueries.Filter"/>), so a show
/// counts as unwatched while one visible episode is. The pick is <see cref="RandomPick"/> with the seed, never SQL random.
/// </summary>
public sealed class SurpriseService(IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, IItemKinds kinds)
{
    public async Task<ItemCard?> PickAsync(ItemViewer viewer, SurpriseFilter filter, int seed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(filter);
        var ids = await CandidatesAsync(viewer, filter, cancellationToken).ConfigureAwait(false);
        var picked = RandomPick.Take(ids, 1, seed);
        if (picked.Count == 0)
            return null;
        var cards = await items.CardsAsync(viewer, picked, cancellationToken).ConfigureAwait(false);
        return cards.Count == 0 ? null : cards[0];
    }

    /// <summary>Every id <see cref="PickAsync"/> chooses from.</summary>
    public async Task<List<Guid>> CandidatesAsync(ItemViewer viewer, SurpriseFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(filter);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await RecentlyAddedHub.VisibleLibrariesAsync(db, kinds, viewer, cancellationToken).ConfigureAwait(false);
        if (filter.LibraryId is { } only)
            libraries = [.. libraries.Where(id => id == only)];
        if (libraries.Count == 0)
            return [];

        var visible = db.VisibleItemsFor(viewer);
        var titles = ItemQueries.Filter(db, kinds, viewer, visible.Where(i => libraries.Contains(i.LibraryId)),
            new ItemQuery(null, null, null, filter.Genre, null, false, null, null, Watched: filter.Unwatched ? false : null));
        if (filter.MaxAgeRating is { } maxAge)
            titles = titles.Where(i => i.EffectiveAgeRating != null && i.EffectiveAgeRating <= maxAge);
        if (filter.MinItemRating is { } minRating)
            titles = titles.Where(i => i.Rating != null && i.Rating >= minRating);

        var standalone = kinds.ListedWithRole(ItemKindRole.Standalone);
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var movies = titles.Where(i => standalone.Contains(i.Kind));
        var shows = titles.Where(show => series.Contains(show.Kind)
            && visible.Any(s => s.ParentId == show.Id && groups.Contains(s.Kind)
                && visible.Any(e => e.ParentId == s.Id && entries.Contains(e.Kind))));

        if (filter.MaxRuntimeMinutes is not { } minutes)
        {
            var movieIds = await movies.Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var showIds = await shows.Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            return [.. movieIds, .. showIds];
        }
        var max = TimeSpan.FromMinutes(minutes);
        return [.. await FittingMoviesAsync(db, movies, max, cancellationToken).ConfigureAwait(false),
            .. await FittingShowsAsync(db, visible, shows, groups, entries, max, cancellationToken).ConfigureAwait(false)];
    }

    private static async Task<List<Guid>> FittingMoviesAsync(SnugshelfDbContext db, IQueryable<Item> movies, TimeSpan max, CancellationToken cancellationToken)
    {
        var rows = await movies.Select(i => new { i.Id, i.Runtime }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var versions = await VersionRuntimesAsync(db, movies, cancellationToken).ConfigureAwait(false);
        return [.. rows.Where(r => SurpriseRuntimes.Fits(SurpriseRuntimes.Effective(r.Runtime, versions[r.Id]), max)).Select(r => r.Id)];
    }

    private static async Task<List<Guid>> FittingShowsAsync(
        SnugshelfDbContext db, IQueryable<Item> visible, IQueryable<Item> shows, IReadOnlyList<ItemKind> groups, IReadOnlyList<ItemKind> entries, TimeSpan max,
        CancellationToken cancellationToken)
    {
        var seasons = visible.Where(s => groups.Contains(s.Kind) && shows.Any(show => show.Id == s.ParentId));
        var episodes = visible.Where(e => entries.Contains(e.Kind) && seasons.Any(s => s.Id == e.ParentId));
        var rows = await (from e in episodes
                          join s in seasons on e.ParentId equals s.Id
                          select new { ShowId = s.ParentId!.Value, e.Id, e.Runtime })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var versions = await VersionRuntimesAsync(db, episodes, cancellationToken).ConfigureAwait(false);
        return [.. rows
            .Select(r => (r.ShowId, Runtime: SurpriseRuntimes.Effective(r.Runtime, versions[r.Id])))
            .Where(r => r.Runtime is not null)
            .GroupBy(r => r.ShowId, r => r.Runtime!.Value)
            .Where(g => SurpriseRuntimes.Fits(SurpriseRuntimes.EpisodeRuntime(g), max))
            .Select(g => g.Key)];
    }

    /// <summary>Runtimes of the present versions of the items in <paramref name="owners"/> without an own runtime.</summary>
    private static async Task<ILookup<Guid, TimeSpan>> VersionRuntimesAsync(SnugshelfDbContext db, IQueryable<Item> owners, CancellationToken cancellationToken)
    {
        var rows = await db.MediaVersions.AsNoTracking()
            .Where(v => v.RemovedAt == null && v.Runtime != null && owners.Any(o => o.Id == v.ItemId && o.Runtime == null))
            .Select(v => new { v.ItemId, v.Runtime }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.ToLookup(r => r.ItemId, r => r.Runtime!.Value);
    }
}
