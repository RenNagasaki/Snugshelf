using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Home;

/// <summary>
/// Carousel hub "Neu auf deinem Regal" (D121), one result without a library, at most <see cref="Limit"/> movies and series.
/// The default set of libraries is <c>ServerSettings.FeaturedLibraryIds</c> when not empty (D125), else all visible ones.
/// Mode per user (D152): <c>newest</c> takes the newest titles of the default set; <c>random</c> ranks every visible movie
/// and every series with a visible episode of the user's own libraries (visible ones only, none left = the default set)
/// with <see cref="RandomPick"/> and the seed of <see cref="HomeContext"/>. The candidates come from
/// <see cref="IFeaturedCandidateCache"/>, which matches <see cref="CandidatesAsync"/> on the database (D154). With
/// <see cref="HomeContext.LibraryId"/> both modes draw only from that library (library Start tab, D155).
/// </summary>
public sealed class FeaturedHub(IFeaturedCandidateCache candidateCache, IItemKinds kinds) : IHomeHub
{
    public const string Key = "featured";

    public const int Limit = 5;

    public int Order => 5;

    public async Task<IReadOnlyList<HomeHubResult>> GetAsync(SnugshelfDbContext db, ItemViewer viewer, HomeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(context);
        var featured = await db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.FeaturedLibraryIds)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var choice = await db.Users.AsNoTracking().Where(u => u.Id == viewer.UserId)
            .Select(u => new { u.HomeCarouselRandom, u.HomeCarouselLibraryIds }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var libraries = await RecentlyAddedHub.VisibleLibrariesAsync(db, kinds, viewer, cancellationToken).ConfigureAwait(false);
        if (context.LibraryId is { } only)
        {
            if (!libraries.Contains(only))
                return [];
            libraries = [only];
        }
        List<Guid> defaults = featured.Count == 0 || context.LibraryId is not null ? libraries : [.. libraries.Where(featured.Contains)];
        if (choice is { HomeCarouselRandom: true })
        {
            var own = libraries.Where(choice.HomeCarouselLibraryIds.Contains).ToList();
            var candidates = await candidateCache.CandidatesAsync(viewer, own.Count > 0 ? own : defaults, cancellationToken).ConfigureAwait(false);
            var picked = RandomPick.Take(candidates, Limit, context.Seed);
            return picked.Count == 0 ? [] : [new HomeHubResult(Key, null, picked, HomeCarouselModes.Random)];
        }
        var entries = new List<RecentlyAddedHub.Entry>();
        foreach (var libraryId in defaults)
            entries.AddRange(await RecentlyAddedHub.NewestAsync(db, kinds, viewer, libraryId, Limit, cancellationToken).ConfigureAwait(false));
        var items = RecentlyAddedHub.NewestFirst(entries).Take(Limit).Select(e => e.Id).ToList();
        return items.Count == 0 ? [] : [new HomeHubResult(Key, null, items, HomeCarouselModes.Newest)];
    }

    /// <summary>Visible movies and visible series with at least one visible episode (the rule of <see cref="RecentlyAddedHub.NewestAsync"/>) in <paramref name="libraries"/>.</summary>
    public static async Task<List<Guid>> CandidatesAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyCollection<Guid> libraries,
        CancellationToken cancellationToken)
    {
        var movies = await MovieCandidatesAsync(db, kinds, viewer, libraries, cancellationToken).ConfigureAwait(false);
        var shows = await ShowCandidatesAsync(db, kinds, viewer, libraries, cancellationToken).ConfigureAwait(false);
        return [.. movies, .. shows];
    }

    public static async Task<List<Guid>> MovieCandidatesAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyCollection<Guid> libraries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(libraries);
        if (libraries.Count == 0)
            return [];
        var standalone = kinds.ListedWithRole(ItemKindRole.Standalone);
        return await Visible(db, viewer, libraries).Where(i => standalone.Contains(i.Kind)).Select(i => i.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An <c>EXISTS</c> per series stops at its first visible episode instead of joining every episode.</summary>
    public static async Task<List<Guid>> ShowCandidatesAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyCollection<Guid> libraries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(libraries);
        if (libraries.Count == 0)
            return [];
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var visible = Visible(db, viewer, libraries);
        return await visible
            .Where(show => series.Contains(show.Kind)
                && visible.Any(s => s.ParentId == show.Id && groups.Contains(s.Kind)
                    && visible.Any(e => e.ParentId == s.Id && entries.Contains(e.Kind))))
            .Select(show => show.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IQueryable<Item> Visible(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyCollection<Guid> libraries)
    {
        ArgumentNullException.ThrowIfNull(db);
        var ids = libraries.ToList();
        return db.VisibleItemsFor(viewer).Where(i => ids.Contains(i.LibraryId));
    }
}
