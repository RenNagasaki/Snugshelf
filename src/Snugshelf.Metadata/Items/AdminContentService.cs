using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// Match state of a movie or show in the admin content overview (D155 (8)), derived from the item: <see cref="Unmatched"/>
/// without a tmdb, imdb or tvdb id (the rule of <c>GET /libraries/{id}/unmatched</c>), <see cref="Manual"/> with an id and
/// locked external ids (a fix-match), <see cref="Matched"/> with an id found by the scan or the refresh.
/// </summary>
public enum AdminMatchState
{
    Unmatched,
    Matched,
    Manual,
}

/// <summary>Sort of <c>GET /admin/content</c>; items without a value come last in both directions, ties by title, then id.</summary>
public enum AdminContentSort
{
    Title,
    Year,
    MatchState,
    CatalogueId,
    AddedAt,
}

/// <summary>
/// One row of the admin content overview. <see cref="Poster"/> is signed like item images (relative to <c>Http:BaseUrl</c>),
/// <c>null</c> without a poster; <see cref="CatalogueId"/> (D166) is <c>null</c> without an external id of the catalogue provider.
/// </summary>
public sealed record AdminContentRow(
    Guid Id, Guid LibraryId, ItemKind Kind, string Title, int? Year, ItemImageView? Poster, AdminMatchState MatchState, CatalogueId? CatalogueId,
    DateTimeOffset AddedAt);

/// <summary>A page of the admin content overview: <see cref="Total"/> rows match the filters, <see cref="Page"/> counts from 1.</summary>
public sealed record AdminContentPage(IReadOnlyList<AdminContentRow> Items, int Total, int Page, int PageSize);

/// <summary>Filters, sort and page of <c>GET /admin/content</c>. <see cref="LibraryId"/> empty = every library.</summary>
public sealed record AdminContentQuery(
    Guid? LibraryId, string? Query, bool Unmatched, AdminContentSort Sort, bool Desc, int Page, int PageSize);

/// <summary>
/// Admin content overview (D155 (8)): the movies and shows of <c>VisibleItemsFor(ItemViewer.Admin)</c> (not removed, library
/// not being deleted, no clips) with search over the folded titles, the unmatched filter, sort and page-number paging.
/// </summary>
public sealed class AdminContentService(IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, IItemKinds kinds)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxQueryLength = 200;

    private static readonly string LockedExternalIds = "\"" + LockedFields.ExternalIds + "\"";

    public async Task<ItemResult<AdminContentPage>> ListAsync(Guid adminId, AdminContentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1)
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, "page must be 1 or more.");
        if (query.PageSize is < 1 or > MaxPageSize)
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"pageSize must be between 1 and {MaxPageSize}.");
        var text = query.Query?.Trim();
        if (text is { Length: > MaxQueryLength })
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"query must have at most {MaxQueryLength} characters.");

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (query.LibraryId is { } libraryId && !await db.Libraries.AnyAsync(l => l.Id == libraryId, cancellationToken).ConfigureAwait(false))
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status404NotFound, ItemService.LibraryNotFoundCode, "Library not found.");

        var viewer = ItemViewer.Admin(adminId);
        var titles = kinds.ListedTopLevel();
        var filtered = db.VisibleItemsFor(viewer).Where(i => i.ParentId == null && titles.Contains(i.Kind));
        if (query.LibraryId is { } library)
            filtered = filtered.Where(i => i.LibraryId == library);
        if (!string.IsNullOrEmpty(text) && TextKeys.Fold(text) is { Length: > 0 } folded)
            filtered = filtered.Where(i => i.SearchText.Contains(folded));

        var identity = MetadataRefresher.IdentityProviderNames.ToList();
        var marker = LockedExternalIds;
        var provider = TransitionalCatalogue.TmdbProviderId;
        var rows = filtered.Select(i => new Row
        {
            Item = i,
            HasIdentity = db.ExternalIds.Any(e => e.ItemId == i.Id && identity.Contains(e.Provider)),
            Locked = i.LockedFields.Contains(marker),
            CatalogueKey = db.ExternalIds.Where(e => e.ItemId == i.Id && e.Provider == provider).Select(e => e.Value).FirstOrDefault(),
        });
        if (query.Unmatched)
            rows = rows.Where(r => !r.HasIdentity);

        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);
        var page = await Ordered(rows, query.Sort, query.Desc)
            .Skip((int)Math.Min((long)(query.Page - 1) * query.PageSize, int.MaxValue)).Take(query.PageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var ids = page.Select(r => r.Item.Id).ToList();
        var posters = (await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.ItemId) && i.Kind == ImageKind.Poster)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(i => i.ItemId);
        var generation = await TokenGenerations.OfAsync(db, adminId, cancellationToken).ConfigureAwait(false);
        var result = page.Select(r =>
        {
            var poster = posters[r.Item.Id].OrderBy(p => p.Id).FirstOrDefault();
            return new AdminContentRow(
                r.Item.Id, r.Item.LibraryId, r.Item.Kind, r.Item.Title, r.Item.Year,
                poster is null ? null : new ItemImageView(poster.Id, poster.Kind, items.ImageUrl(adminId, generation, poster.Id), poster.BlurHash),
                StateOf(r.HasIdentity, r.Locked), CatalogueIdOf(provider, r.CatalogueKey), r.Item.AddedAt);
        }).ToList();
        return new ItemResult<AdminContentPage>(new AdminContentPage(result, total, query.Page, query.PageSize), StatusCodes.Status200OK);
    }

    private static CatalogueId? CatalogueIdOf(string provider, string? key) =>
        key is not null && CatalogueId.TryCreate(provider, key, out var id) ? id : null;

    private static AdminMatchState StateOf(bool hasIdentity, bool locked) =>
        !hasIdentity ? AdminMatchState.Unmatched : locked ? AdminMatchState.Manual : AdminMatchState.Matched;

    private static IQueryable<Row> Ordered(IQueryable<Row> rows, AdminContentSort sort, bool desc) => sort switch
    {
        AdminContentSort.Year => Then(rows.OrderBy(r => r.Item.Year == null), r => r.Item.Year, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        AdminContentSort.MatchState => First(rows, r => r.HasIdentity ? (r.Locked ? 2 : 1) : 0, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        // One catalogue provider for now; numeric keys sort by number when shorter ones come first, without parsing in SQL.
        AdminContentSort.CatalogueId => Then(Then(rows.OrderBy(r => r.CatalogueKey == null), r => r.CatalogueKey!.Length, desc), r => r.CatalogueKey, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        AdminContentSort.AddedAt => First(rows, r => r.Item.AddedAt, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        _ => First(rows, r => r.Item.SortKey, desc).ThenBy(r => r.Item.Id),
    };

    private static IOrderedQueryable<Row> First<TKey>(IQueryable<Row> rows, Expression<Func<Row, TKey>> key, bool desc) =>
        desc ? rows.OrderByDescending(key) : rows.OrderBy(key);

    private static IOrderedQueryable<Row> Then<TKey>(IOrderedQueryable<Row> rows, Expression<Func<Row, TKey>> key, bool desc) =>
        desc ? rows.ThenByDescending(key) : rows.ThenBy(key);

    private sealed class Row
    {
        public Item Item { get; init; } = null!;

        public bool HasIdentity { get; init; }

        public bool Locked { get; init; }

        public string? CatalogueKey { get; init; }
    }
}
