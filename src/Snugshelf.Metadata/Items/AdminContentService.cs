using System.Linq.Expressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Images;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// Match state of a movie or show in the admin content overview (D155 (8)), derived from the item: <see cref="Unmatched"/>
/// without an external id of an identity key of its library's effective provider list (the rule of
/// <c>GET /libraries/{id}/unmatched</c>, D169 (4)), <see cref="Manual"/> with an id and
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
/// <c>null</c> without a poster; <see cref="CatalogueId"/> (D166, D169 (10)) is the item's catalogue id from the external ids of
/// the first provider of <see cref="ICatalogueProviderRegistry.ItemIdProviders"/> with a valid key, <c>null</c> without one.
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
public sealed class AdminContentService(
    IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, IItemKinds kinds, IMetadataProviderRegistry metadata, ICatalogueProviderRegistry catalogue)
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxQueryLength = 200;

    private static readonly string LockedExternalIds = "\"" + LockedFields.ExternalIds + "\"";

    public async Task<ItemResult<AdminContentPage>> ListAsync(Guid adminId, AdminContentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Page < 1)
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, "page must be 1 or more.",
                ProblemText.Of("problems.item.field_invalid.admin_content_page"));
        if (query.PageSize is < 1 or > MaxPageSize)
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"pageSize must be between 1 and {MaxPageSize}.",
                ProblemText.Of("problems.item.field_invalid.admin_content_page_size", ("max", MaxPageSize)));
        var text = query.Query?.Trim();
        if (text is { Length: > MaxQueryLength })
            return ItemResult<AdminContentPage>.Fail(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"query must have at most {MaxQueryLength} characters.",
                ProblemText.Of("problems.item.field_invalid.admin_content_query_length", ("max", MaxQueryLength)));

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

        var identity = await IdentityAsync(db, cancellationToken).ConfigureAwait(false);
        var marker = LockedExternalIds;
        var providers = catalogue.ItemIdProviders;
        var position = RegistryPosition(providers);
        Expression<Func<Item, bool, Row>> template = (i, hasIdentity) => new Row
        {
            Item = i,
            HasIdentity = hasIdentity,
            Locked = i.LockedFields.Contains(marker),
            CatalogueKey = db.ExternalIds.Where(e => e.ItemId == i.Id && providers.Contains(e.Provider)).OrderBy(position).Select(e => e.Value).FirstOrDefault(),
        };
        var rows = filtered.Select(Project(db, template, identity));
        if (query.Unmatched)
            rows = rows.Where(r => !r.HasIdentity);

        var total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);
        var page = await Ordered(rows, query.Sort, query.Desc)
            .Skip((int)Math.Min((long)(query.Page - 1) * query.PageSize, int.MaxValue)).Take(query.PageSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var ids = page.Select(r => r.Item.Id).ToList();
        var posters = (await db.ItemImages.AsNoTracking().Where(i => ids.Contains(i.ItemId) && i.Kind == ImageKind.Poster)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToLookup(i => i.ItemId);
        var externalIds = (await db.ExternalIds.AsNoTracking().Where(e => ids.Contains(e.ItemId) && providers.Contains(e.Provider))
            .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(e => e.ItemId, e => KeyValuePair.Create(e.Provider, e.Value.Trim()));
        var generation = await TokenGenerations.OfAsync(db, adminId, cancellationToken).ConfigureAwait(false);
        var result = page.Select(r =>
        {
            var poster = posters[r.Item.Id].OrderBy(p => p.Id).FirstOrDefault();
            return new AdminContentRow(
                r.Item.Id, r.Item.LibraryId, r.Item.Kind, r.Item.Title, r.Item.Year,
                poster is null ? null : new ItemImageView(poster.Id, poster.Kind, items.ImageUrl(adminId, generation, poster.Id), poster.BlurHash),
                StateOf(r.HasIdentity, r.Locked), catalogue.CatalogueIdOf(externalIds[r.Item.Id]), r.Item.AddedAt);
        }).ToList();
        return new ItemResult<AdminContentPage>(new AdminContentPage(result, total, query.Page, query.PageSize), StatusCodes.Status200OK);
    }

    /// <summary>The libraries grouped by their identity keys (D169 (4)), so the filter needs one condition per distinct key set.</summary>
    private async Task<List<(List<Guid> Libraries, List<string> Keys)>> IdentityAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var libraries = await db.Libraries.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. libraries.Select(l => (l.Id, Keys: metadata.IdentityKeys(l).Order(StringComparer.Ordinal).ToList()))
            .GroupBy(l => string.Join('\n', l.Keys), StringComparer.Ordinal)
            .Where(g => g.First().Keys.Count > 0)
            .Select(g => (g.Select(l => l.Id).ToList(), g.First().Keys))];
    }

    /// <summary>The position of an external id's provider in <paramref name="providers"/> (<see cref="ICatalogueProviderRegistry.ItemIdProviders"/>), as one SQL <c>CASE</c>.</summary>
    private static Expression<Func<ExternalId, int>> RegistryPosition(IReadOnlyList<string> providers)
    {
        var id = Expression.Parameter(typeof(ExternalId), "e");
        var provider = Expression.Property(id, nameof(ExternalId.Provider));
        Expression position = Expression.Constant(providers.Count);
        for (var i = providers.Count - 1; i >= 0; i--)
            position = Expression.Condition(Expression.Equal(provider, Expression.Constant(providers[i])), Expression.Constant(i), position);
        return Expression.Lambda<Func<ExternalId, int>>(position, id);
    }

    /// <summary><paramref name="template"/> with its flag replaced by "has an external id of an identity key of its library".</summary>
    private static Expression<Func<Item, Row>> Project(
        SnugshelfDbContext db, Expression<Func<Item, bool, Row>> template, List<(List<Guid> Libraries, List<string> Keys)> identity)
    {
        var item = template.Parameters[0];
        Expression has = Expression.Constant(false);
        foreach (var (libraries, keys) in identity)
        {
            Expression<Func<Item, bool>> part = i => libraries.Contains(i.LibraryId) && db.ExternalIds.Any(e => e.ItemId == i.Id && keys.Contains(e.Provider));
            has = Expression.OrElse(has, new Replace(part.Parameters[0], item).Visit(part.Body));
        }
        return Expression.Lambda<Func<Item, Row>>(new Replace(template.Parameters[1], has).Visit(template.Body), item);
    }

    private sealed class Replace(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    private static AdminMatchState StateOf(bool hasIdentity, bool locked) =>
        !hasIdentity ? AdminMatchState.Unmatched : locked ? AdminMatchState.Manual : AdminMatchState.Matched;

    private static IQueryable<Row> Ordered(IQueryable<Row> rows, AdminContentSort sort, bool desc) => sort switch
    {
        AdminContentSort.Year => Then(rows.OrderBy(r => r.Item.Year == null), r => r.Item.Year, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        AdminContentSort.MatchState => First(rows, r => r.HasIdentity ? (r.Locked ? 2 : 1) : 0, desc).ThenBy(r => r.Item.SortKey).ThenBy(r => r.Item.Id),
        // By the key of the first item id provider with an id, like the shown catalogue id (a key the provider
        // refuses still sorts); numeric keys sort by number when shorter ones come first, without parsing in SQL.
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
