using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Catalogue;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IItemQuery"/> and <see cref="ILibraryQuery"/> for addons (D161): the viewer's view from
/// <see cref="IItemVisibilityCache"/> (<see cref="AddonViewer.IsAdmin"/> <c>false</c> gives a database admin the
/// non-admin view, D138) and items only through <c>VisibleItemsFor</c>, only of registered kinds (D165: items of an
/// unregistered kind are inert). <see cref="AnyWithSettingAsync"/> has no viewer and answers only yes or no. No EF type
/// crosses the contract.
/// </summary>
public sealed class AddonItemQuery(IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, IItemKinds kinds) : IItemQuery, ILibraryQuery
{
    public async Task<IReadOnlyList<ItemSummary>> GetByIdsAsync(AddonViewer viewer, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(itemIds.Count, IItemQuery.MaxLimit, nameof(itemIds));
        if (itemIds.Count == 0 || await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view)
            return [];
        var ids = itemIds.Distinct().ToList();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = (await SummariesAsync(db, Registered(db, view).Where(i => ids.Contains(i.Id)), cancellationToken).ConfigureAwait(false))
            .ToDictionary(i => i.Id);
        return [.. itemIds.Distinct().Where(found.ContainsKey).Select(id => found[id])];
    }

    public async Task<ItemSummaryPage> ListAsync(AddonViewer viewer, Guid libraryId, string? kind, int offset, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        CheckLimit(limit);
        if (await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view || !TryKind(kind, out var itemKind))
            return new ItemSummaryPage([], 0);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = Filter(Registered(db, view), libraryId, itemKind);
        var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);
        var page = await SummariesAsync(db, query.OrderBy(i => i.SortTitle).ThenBy(i => i.Id).Skip(offset).Take(limit), cancellationToken).ConfigureAwait(false);
        return new ItemSummaryPage(page, total);
    }

    public async Task<IReadOnlyList<ItemSummary>> NewestAsync(AddonViewer viewer, Guid? libraryId, string? kind, int limit, CancellationToken cancellationToken = default)
    {
        CheckLimit(limit);
        if (await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view || !TryKind(kind, out var itemKind))
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = Filter(Registered(db, view), libraryId, itemKind).OrderByDescending(i => i.AddedAt).ThenByDescending(i => i.Id).Take(limit);
        return await SummariesAsync(db, query, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ItemSummary>> RandomAsync(AddonViewer viewer, int seed, Guid? libraryId, string? kind, int limit,
        CancellationToken cancellationToken = default)
    {
        CheckLimit(limit);
        if (await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view || !TryKind(kind, out var itemKind))
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var candidates = await Filter(Registered(db, view), libraryId, itemKind).OrderBy(i => i.Id).Select(i => i.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var random = new Random(seed);
        var picked = candidates.OrderBy(_ => random.Next()).Take(limit).ToList();
        var found = (await SummariesAsync(db, Registered(db, view).Where(i => picked.Contains(i.Id)), cancellationToken).ConfigureAwait(false))
            .ToDictionary(i => i.Id);
        return [.. picked.Where(found.ContainsKey).Select(id => found[id])];
    }

    async Task<IReadOnlyList<LibrarySummary>> ILibraryQuery.ListAsync(AddonViewer viewer, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view)
            return [];
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await Libraries(db, view).OrderBy(l => l.Name).ThenBy(l => l.Id).Select(l => new LibrarySummary(l.Id, l.Name, l.Type))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default)
    {
        if (await ViewerAsync(viewer, cancellationToken).ConfigureAwait(false) is not { } view)
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await Libraries(db, view).Where(l => l.Id == libraryId).Select(l => new LibrarySummary(l.Id, l.Name, l.Type))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> AnyWithSettingAsync(string settingKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settingKey);
        if (!Regex.IsMatch(settingKey, AddonContributionValidator.SettingKeyPattern, RegexOptions.CultureInvariant))
            throw new ArgumentException($"A library setting key matches {AddonContributionValidator.SettingKeyPattern}.", nameof(settingKey));
        var on = new CatalogueLibraryFilter(settingKey, true);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var settings = await db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null).Select(l => l.Settings)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return settings.Any(json => CatalogueContent.Passes(on, LibrarySettingKeys.Parse(json)));
    }

    /// <summary>The kind string of an item as addons see it (<c>movie</c>, <c>show</c>, <c>season</c>, <c>episode</c>, <c>clip</c>).</summary>
    public static string KindName(ItemKind kind) => kind.Value;

    private async ValueTask<ItemViewer?> ViewerAsync(AddonViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        return await visibility.GetViewerAsync(viewer.UserId, viewer.IsAdmin, cancellationToken).ConfigureAwait(false);
    }

    private IQueryable<Item> Registered(SnugshelfDbContext db, ItemViewer view)
    {
        var registered = kinds.All;
        return db.VisibleItemsFor(view).Where(i => registered.Contains(i.Kind));
    }

    private static IQueryable<Library> Libraries(SnugshelfDbContext db, ItemViewer view)
    {
        var libraries = db.Libraries.AsNoTracking().Where(l => l.DeletingAt == null);
        if (view.IsAdmin)
            return libraries;
        var ids = view.LibraryIds.ToList();
        return libraries.Where(l => ids.Contains(l.Id));
    }

    private static IQueryable<Item> Filter(IQueryable<Item> items, Guid? libraryId, ItemKind? kind)
    {
        if (libraryId is { } library)
            items = items.Where(i => i.LibraryId == library);
        if (kind is { } itemKind)
            items = items.Where(i => i.Kind == itemKind);
        return items;
    }

    private bool TryKind(string? kind, out ItemKind? itemKind)
    {
        itemKind = null;
        if (kind is null)
            return true;
        if (!ItemKind.TryParse(kind, out var value) || kinds.Describe(value) is null)
            return false;
        itemKind = value;
        return true;
    }

    private static void CheckLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IItemQuery.MaxLimit);
    }

    private static async Task<IReadOnlyList<ItemSummary>> SummariesAsync(SnugshelfDbContext db, IQueryable<Item> items, CancellationToken cancellationToken)
    {
        var rows = await items.Select(i => new { i.Id, i.LibraryId, i.Kind, i.Title, i.Year }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = rows.Select(r => r.Id).ToList();
        var images = (await db.ItemImages.AsNoTracking().Where(m => ids.Contains(m.ItemId)).OrderBy(m => m.Kind).ThenBy(m => m.Id)
                .Select(m => new { m.ItemId, m.Id }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(m => m.ItemId, m => m.Id);
        return [.. rows.Select(r => new ItemSummary(r.Id, r.LibraryId, KindName(r.Kind), r.Title, r.Year, [.. images[r.Id]]))];
    }
}
