using System.Globalization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Collections;

/// <summary>
/// A collection as the viewer sees it (D155 (k)). <see cref="Shared"/>: seen by everyone with access to the library
/// (TMDB/NFO collections count as shared), else the viewer's own personal one. <see cref="ItemCount"/> and
/// <see cref="Preview"/> (up to four cards in the collection's order) count only members the viewer sees, in the library
/// asked for. <see cref="Filter"/> only for smart collections. <see cref="ContainsItem"/> only for manual collections when
/// the list was asked with <c>itemId</c>. <see cref="Provider"/>: the metadata provider of a <c>provider</c> collection
/// (<c>tmdb</c>), <c>null</c> for an NFO set and for manual and smart collections (D166).
/// </summary>
public sealed record CollectionView(
    Guid Id,
    string Name,
    CollectionKind Kind,
    string? Provider,
    bool Shared,
    Guid? LibraryId,
    bool CanEdit,
    int ItemCount,
    IReadOnlyList<ItemCard> Preview,
    SmartCollectionFilter? Filter = null,
    bool? ContainsItem = null,
    DateTimeOffset? CreatedAt = null);

/// <summary>One collection with a page of its visible members in the collection's order (manual: as arranged, TMDB/NFO: by year, smart: by title).</summary>
public sealed record CollectionPage(CollectionView Collection, IReadOnlyList<ItemCard> Items, string? NextCursor);

/// <summary>
/// <c>POST /collections</c>: <see cref="Kind"/> <c>manual</c> or <c>smart</c>, <see cref="Shared"/> needs an admin,
/// <see cref="Filter"/> only and always for smart ones, <see cref="ItemIds"/> optional first members of a manual one.
/// </summary>
public sealed record CollectionCreate(
    Guid? LibraryId, string? Name, CollectionKind? Kind, bool? Shared = null, SmartCollectionFilter? Filter = null, IReadOnlyList<Guid>? ItemIds = null);

/// <summary><c>PATCH /collections/{id}</c>: a new name and, for smart collections, a new filter; missing = unchanged.</summary>
public sealed record CollectionPatch(string? Name = null, SmartCollectionFilter? Filter = null);

/// <summary>
/// <c>PUT /collections/{id}/items</c> of a manual collection, applied in this order: <see cref="Remove"/> takes members out
/// (unknown ones are ignored), <see cref="Add"/> appends movies and shows of the collection's library (members stay where
/// they are), <see cref="Order"/> is the new order of every member the caller sees afterwards; members the caller cannot
/// see keep their places between them.
/// </summary>
public sealed record CollectionItemsChange(IReadOnlyList<Guid>? Add = null, IReadOnlyList<Guid>? Remove = null, IReadOnlyList<Guid>? Order = null);

/// <summary>
/// Manual and smart collections (D155 (k), (s)) next to the automatic TMDB/NFO ones. Rights per
/// <see cref="CollectionAccess"/>; shared ones only by admins, personal ones by any user who is not a guest. Items only
/// through <c>VisibleItemsFor</c>, cards through <see cref="ItemService.CardsAsync(ItemViewer, IReadOnlyList{Guid}, CancellationToken)"/>.
/// </summary>
public sealed class CollectionService(IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, IItemKinds kinds, TimeProvider time)
{
    public const string NotFoundCode = "collection.not_found";
    public const string ForbiddenCode = "collection.forbidden";
    public const string ReadOnlyCode = "collection.read_only";
    public const string NotManualCode = "collection.not_manual";
    public const string NameInvalidCode = "collection.name_invalid";
    public const string KindInvalidCode = "collection.kind_invalid";
    public const string FilterInvalidCode = "collection.filter_invalid";
    public const string LibraryInvalidCode = "collection.library_invalid";
    public const string WrongLibraryCode = "collection.wrong_library";
    public const string ItemInvalidCode = "collection.item_invalid";
    public const string OrderInvalidCode = "collection.order_invalid";
    public const string TooLargeCode = "collection.too_large";
    public const string ConflictCode = "collection.conflict";
    public const string ItemNotFoundCode = "item.not_found";

    /// <summary>Members of a manual collection at most.</summary>
    public const int MaxMembers = 1000;

    public const int PreviewSize = 4;

    public const int DefaultLimit = 100;

    public const int MaxLimit = 500;

    /// <summary>
    /// Collections of a library (<c>GET /libraries/{id}/collections</c>): TMDB/NFO collections with a member the viewer sees
    /// in the library, the library's shared collections and the viewer's own personal ones, by name.
    /// </summary>
    public async Task<ItemResult<IReadOnlyList<CollectionView>>> ListAsync(ItemViewer viewer, Guid libraryId, Guid? itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await LibraryVisibleAsync(db, viewer, libraryId, cancellationToken).ConfigureAwait(false))
            return ItemResult<IReadOnlyList<CollectionView>>.Fail(StatusCodes.Status404NotFound, ItemService.LibraryNotFoundCode, "Library not found.");
        var userId = viewer.UserId;
        var visible = Top(db.VisibleItemsFor(viewer)).Where(i => i.LibraryId == libraryId);
        var candidates = db.Collections.AsNoTracking().Where(c =>
            (c.Kind == CollectionKind.Provider && db.ItemCollections.Any(l => l.CollectionId == c.Id && visible.Any(i => i.Id == l.ItemId)))
            || (c.Kind != CollectionKind.Provider && c.LibraryId == libraryId && (c.OwnerUserId == null || c.OwnerUserId == userId)));
        var collections = await candidates.ToListAsync(cancellationToken).ConfigureAwait(false);
        var linked = candidates.Where(c => c.Kind != CollectionKind.Smart).Select(c => c.Id);
        var rows = await (from l in db.ItemCollections
                          join i in visible on l.ItemId equals i.Id
                          where linked.Contains(l.CollectionId)
                          select new MemberRow(l.CollectionId, i.Id, l.Position, i.Year, i.SortKey))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var byCollection = rows.ToLookup(r => r.CollectionId);

        var summaries = new Dictionary<Guid, (int Count, List<Guid> Preview, bool? Contains)>();
        foreach (var collection in collections)
        {
            if (collection.Kind == CollectionKind.Smart)
            {
                var (count, preview) = await SummaryAsync(db, viewer, collection, libraryId, cancellationToken).ConfigureAwait(false);
                summaries[collection.Id] = (count, preview, null);
                continue;
            }
            var members = byCollection[collection.Id].ToList();
            IEnumerable<MemberRow> ordered = collection.Kind == CollectionKind.Manual
                ? members.OrderBy(m => m.Position is null).ThenBy(m => m.Position).ThenBy(m => m.SortKey, StringComparer.Ordinal).ThenBy(m => m.ItemId)
                : members.OrderBy(m => m.Year is null).ThenBy(m => m.Year).ThenBy(m => m.SortKey, StringComparer.Ordinal).ThenBy(m => m.ItemId);
            bool? contains = collection.Kind == CollectionKind.Manual && itemId is { } wanted ? members.Any(m => m.ItemId == wanted) : null;
            summaries[collection.Id] = (members.Count, [.. ordered.Take(PreviewSize).Select(m => m.ItemId)], contains);
        }
        var cards = (await items.CardsAsync(viewer, [.. summaries.Values.SelectMany(s => s.Preview)], cancellationToken).ConfigureAwait(false))
            .ToDictionary(c => c.Id);
        return new ItemResult<IReadOnlyList<CollectionView>>(
            [.. collections
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id)
                .Select(c =>
                {
                    var summary = summaries[c.Id];
                    return View(viewer, c, summary.Count, [.. summary.Preview.Where(cards.ContainsKey).Select(id => cards[id])], summary.Contains);
                })],
            StatusCodes.Status200OK);
    }

    /// <summary>
    /// One collection with a page of its members (offset cursor). <paramref name="libraryId"/> narrows a TMDB/NFO collection to
    /// one library; a TMDB/NFO collection without a visible member there is not found.
    /// </summary>
    public async Task<ItemResult<CollectionPage>> GetAsync(ItemViewer viewer, Guid id, Guid? libraryId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var offset = 0;
        if (cursor is { Length: > 0 } && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset < 0))
            return ItemResult<CollectionPage>.Fail(StatusCodes.Status400BadRequest, ItemService.CursorInvalidCode, "The cursor is not valid.");
        var take = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var collection = await CollectionAccess.FindAsync(db, viewer, id, cancellationToken).ConfigureAwait(false);
        if (collection is null)
            return NotFound<CollectionPage>();
        var scope = collection.Kind == CollectionKind.Provider ? libraryId : null;
        var members = await CollectionMembers.RestrictAsync(db, kinds, viewer, db.VisibleItemsFor(viewer), collection, scope, cancellationToken).ConfigureAwait(false);
        var count = await members.CountAsync(cancellationToken).ConfigureAwait(false);
        if (collection.Kind == CollectionKind.Provider && count == 0)
            return NotFound<CollectionPage>();
        var ids = await Ordered(db, collection, members).Skip(offset).Take(take + 1).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var next = ids.Count > take ? (offset + take).ToString(CultureInfo.InvariantCulture) : null;
        var page = await items.CardsAsync(viewer, [.. ids.Take(take)], cancellationToken).ConfigureAwait(false);
        var preview = offset == 0
            ? page.Take(PreviewSize).ToList()
            : (await items.CardsAsync(viewer, await Ordered(db, collection, members).Take(PreviewSize).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false)).ToList();
        return new ItemResult<CollectionPage>(new CollectionPage(View(viewer, collection, count, preview, null), page, next), StatusCodes.Status200OK);
    }

    public async Task<ItemResult<CollectionView>> CreateAsync(ItemViewer viewer, CollectionCreate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        if (ValidName(input.Name) is not { } name)
            return NameInvalid<CollectionView>();
        if (input.Kind is not (CollectionKind.Manual or CollectionKind.Smart))
            return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, KindInvalidCode, "kind must be manual or smart.",
                ProblemText.Of("problems.collection.kind_invalid.manual_or_smart"));
        if (input.LibraryId is not { } libraryId)
            return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, LibraryInvalidCode, "libraryId is required.",
                ProblemText.Of("problems.collection.library_invalid.required"));
        var smart = input.Kind == CollectionKind.Smart;
        string? filterJson = null;
        if (smart)
        {
            if (input.ItemIds is { Count: > 0 })
                return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, KindInvalidCode, "A smart collection takes no itemIds.",
                    ProblemText.Of("problems.collection.kind_invalid.smart_items"));
            if (FilterJsonOf(input.Filter) is not { } json)
                return FilterInvalid<CollectionView>(input.Filter);
            filterJson = json;
        }
        else if (input.Filter is not null)
        {
            return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, KindInvalidCode, "A manual collection takes no filter.",
                ProblemText.Of("problems.collection.kind_invalid.manual_filter"));
        }
        var shared = input.Shared == true;
        if (shared && !viewer.IsAdmin)
            return Forbidden<CollectionView>("Only admins create shared collections.", ProblemText.Of("problems.collection.forbidden.shared_create"));

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        var guest = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => (bool?)u.IsGuest).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (guest is not false)
            return Forbidden<CollectionView>("Guests do not create collections.", ProblemText.Of("problems.collection.forbidden.guest"));
        var library = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId && l.DeletingAt == null).Select(l => new { l.Id, l.Type })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (library is null || !(viewer.IsAdmin || viewer.LibraryIds.Contains(libraryId)))
            return ItemResult<CollectionView>.Fail(StatusCodes.Status404NotFound, ItemService.LibraryNotFoundCode, "Library not found.");
        if (kinds.ForLibraryType(library.Type).All(d => !d.Flags.HasFlag(ItemKindFlags.Listed)))
            return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, LibraryInvalidCode, "Collections exist only in movie and show libraries.");

        var collection = new Collection
        {
            Name = name, NameKey = MetadataLinks.Key(name), Kind = input.Kind.Value, OwnerUserId = shared ? null : userId, LibraryId = libraryId,
            FilterJson = filterJson, CreatedAt = time.GetUtcNow(),
        };
        db.Collections.Add(collection);
        if (input.ItemIds is { Count: > 0 } itemIds)
        {
            var resolved = await ResolveAsync(db, viewer, libraryId, itemIds, cancellationToken).ConfigureAwait(false);
            if (resolved.Code is not null)
                return ItemResult<CollectionView>.Fail(resolved);
            var position = 0;
            foreach (var itemId in resolved.Value!)
                db.ItemCollections.Add(new ItemCollection { ItemId = itemId, CollectionId = collection.Id, Position = position++, AddedByUserId = userId });
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var view = await SingleViewAsync(db, viewer, collection, cancellationToken).ConfigureAwait(false);
        return new ItemResult<CollectionView>(view, StatusCodes.Status201Created);
    }

    public async Task<ItemResult<CollectionView>> PatchAsync(ItemViewer viewer, Guid id, CollectionPatch input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        var name = input.Name is null ? null : ValidName(input.Name);
        if (input.Name is not null && name is null)
            return NameInvalid<CollectionView>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = await EditableAsync<CollectionView>(db, viewer, id, cancellationToken).ConfigureAwait(false);
        if (found.Failure is { } failure)
            return failure;
        var collection = await db.Collections.SingleAsync(c => c.Id == id, cancellationToken).ConfigureAwait(false);
        if (input.Filter is not null)
        {
            if (collection.Kind != CollectionKind.Smart)
                return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, KindInvalidCode, "Only a smart collection has a filter.",
                    ProblemText.Of("problems.collection.kind_invalid.filter_on_manual"));
            if (FilterJsonOf(input.Filter) is not { } json)
                return FilterInvalid<CollectionView>(input.Filter);
            collection.FilterJson = json;
        }
        if (name is not null)
        {
            collection.Name = name;
            collection.NameKey = MetadataLinks.Key(name);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ItemResult<CollectionView>(await SingleViewAsync(db, viewer, collection, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    public async Task<ItemResult<bool>> DeleteAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = await EditableAsync<bool>(db, viewer, id, cancellationToken).ConfigureAwait(false);
        if (found.Failure is { } failure)
            return failure;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.ItemCollections.Where(l => l.CollectionId == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Collections.Where(c => c.Id == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ItemResult<bool>(true, StatusCodes.Status204NoContent);
    }

    public async Task<ItemResult<CollectionView>> ChangeItemsAsync(ItemViewer viewer, Guid id, CollectionItemsChange input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var found = await EditableAsync<CollectionView>(db, viewer, id, cancellationToken).ConfigureAwait(false);
        if (found.Failure is { } failure)
            return failure;
        var collection = found.Collection!;
        if (collection.Kind != CollectionKind.Manual)
            return ItemResult<CollectionView>.Fail(StatusCodes.Status409Conflict, NotManualCode, "Only a manual collection has members to arrange.");
        var libraryId = collection.LibraryId!.Value;
        var rows = await db.ItemCollections.Where(l => l.CollectionId == id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var members = rows.OrderBy(r => r.Position is null).ThenBy(r => r.Position).ThenBy(r => r.ItemId).ToList();

        if (input.Remove is { Count: > 0 } remove)
        {
            var gone = remove.ToHashSet();
            db.ItemCollections.RemoveRange(members.Where(m => gone.Contains(m.ItemId)));
            members.RemoveAll(m => gone.Contains(m.ItemId));
        }
        if (input.Add is { Count: > 0 } add)
        {
            var known = members.Select(m => m.ItemId).ToHashSet();
            var fresh = add.Where(a => !known.Contains(a)).Distinct().ToList();
            if (members.Count + fresh.Count > MaxMembers)
                return TooLarge<CollectionView>();
            var resolved = await ResolveAsync(db, viewer, libraryId, fresh, cancellationToken).ConfigureAwait(false);
            if (resolved.Code is not null)
                return ItemResult<CollectionView>.Fail(resolved);
            foreach (var itemId in resolved.Value!)
            {
                var row = new ItemCollection { ItemId = itemId, CollectionId = id, AddedByUserId = viewer.UserId };
                db.ItemCollections.Add(row);
                members.Add(row);
            }
        }
        if (input.Order is { } order)
        {
            var memberIds = members.Select(m => m.ItemId).ToList();
            var seen = (await db.VisibleItemsFor(viewer).Where(i => memberIds.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToHashSet();
            if (order.Count != seen.Count || order.Distinct().Count() != order.Count || !order.All(seen.Contains))
                return ItemResult<CollectionView>.Fail(StatusCodes.Status400BadRequest, OrderInvalidCode, "order must list every member you see exactly once.");
            var byId = members.ToDictionary(m => m.ItemId);
            var queue = new Queue<Guid>(order);
            members = [.. members.Select(m => seen.Contains(m.ItemId) ? byId[queue.Dequeue()] : m)];
        }
        for (var position = 0; position < members.Count; position++)
            members[position].Position = position;
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return ItemResult<CollectionView>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The collection changed at the same time, read it again.");
        }
        return new ItemResult<CollectionView>(await SingleViewAsync(db, viewer, collection, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    private sealed record MemberRow(Guid CollectionId, Guid ItemId, int? Position, int? Year, string SortKey);

    private sealed record Editable<T>(Collection? Collection, ItemResult<T>? Failure);

    /// <summary>The collection when the viewer may change it, else the failure: unknown or hidden 404, TMDB/NFO 409, a shared one for a non-admin 403.</summary>
    private static async Task<Editable<T>> EditableAsync<T>(SnugshelfDbContext db, ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        var collection = await CollectionAccess.FindAsync(db, viewer, id, cancellationToken).ConfigureAwait(false);
        if (collection is null)
            return new(null, NotFound<T>());
        if (collection.Kind == CollectionKind.Provider)
            return new(null, ItemResult<T>.Fail(StatusCodes.Status409Conflict, ReadOnlyCode, "TMDB and NFO collections follow the metadata and cannot be changed."));
        if (!CollectionAccess.CanEdit(viewer, collection))
            return new(null, Forbidden<T>("Only admins change shared collections.", ProblemText.Of("problems.collection.forbidden.shared_change")));
        return new(collection, null);
    }

    /// <summary>Visible movies and shows of <paramref name="libraryId"/> in the given order: unknown or hidden 404, another library 400 <c>collection.wrong_library</c>, not a movie or show 400.</summary>
    private async Task<ItemResult<List<Guid>>> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, Guid libraryId, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        var wanted = itemIds.Distinct().ToList();
        if (wanted.Count > MaxMembers)
            return TooLarge<List<Guid>>();
        if (wanted.Count == 0)
            return new ItemResult<List<Guid>>(wanted, StatusCodes.Status200OK);
        var found = await db.VisibleItemsFor(viewer).Where(i => wanted.Contains(i.Id)).Select(i => new { i.Id, i.LibraryId, i.Kind })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (found.Count != wanted.Count)
            return ItemResult<List<Guid>>.Fail(StatusCodes.Status404NotFound, ItemNotFoundCode, "Item not found.");
        if (found.Any(i => i.LibraryId != libraryId))
            return ItemResult<List<Guid>>.Fail(StatusCodes.Status400BadRequest, WrongLibraryCode, "A collection holds only titles of its own library.");
        var titles = kinds.ListedTopLevel();
        if (found.Any(i => !titles.Contains(i.Kind)))
            return ItemResult<List<Guid>>.Fail(StatusCodes.Status400BadRequest, ItemInvalidCode, "A collection holds movies and shows only.");
        return new ItemResult<List<Guid>>(wanted, StatusCodes.Status200OK);
    }

    private async Task<CollectionView> SingleViewAsync(SnugshelfDbContext db, ItemViewer viewer, Collection collection, CancellationToken cancellationToken)
    {
        var (count, preview) = await SummaryAsync(db, viewer, collection, null, cancellationToken).ConfigureAwait(false);
        var cards = await items.CardsAsync(viewer, preview, cancellationToken).ConfigureAwait(false);
        return View(viewer, collection, count, cards, null);
    }

    private async Task<(int Count, List<Guid> Preview)> SummaryAsync(SnugshelfDbContext db, ItemViewer viewer, Collection collection, Guid? libraryId,
        CancellationToken cancellationToken)
    {
        var members = await CollectionMembers.RestrictAsync(db, kinds, viewer, db.VisibleItemsFor(viewer), collection, libraryId, cancellationToken).ConfigureAwait(false);
        var count = await members.CountAsync(cancellationToken).ConfigureAwait(false);
        var preview = count == 0
            ? []
            : await Ordered(db, collection, members).Take(PreviewSize).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return (count, preview);
    }

    /// <summary>Order of the members: manual as arranged, TMDB/NFO by year, smart by title; ties by sort key and id.</summary>
    private static IQueryable<Item> Ordered(SnugshelfDbContext db, Collection collection, IQueryable<Item> members)
    {
        var id = collection.Id;
        return collection.Kind switch
        {
            CollectionKind.Manual =>
                from i in members
                join l in db.ItemCollections.Where(l => l.CollectionId == id) on i.Id equals l.ItemId
                orderby l.Position == null, l.Position, i.SortKey, i.Id
                select i,
            CollectionKind.Provider => members.OrderBy(i => i.Year == null).ThenBy(i => i.Year).ThenBy(i => i.SortKey).ThenBy(i => i.Id),
            _ => members.OrderBy(i => i.SortKey).ThenBy(i => i.Id),
        };
    }

    private IQueryable<Item> Top(IQueryable<Item> items)
    {
        var titles = kinds.ListedTopLevel();
        return items.Where(i => titles.Contains(i.Kind));
    }

    private static async Task<bool> LibraryVisibleAsync(SnugshelfDbContext db, ItemViewer viewer, Guid libraryId, CancellationToken cancellationToken) =>
        (viewer.IsAdmin || viewer.LibraryIds.Contains(libraryId))
        && await db.Libraries.AnyAsync(l => l.Id == libraryId && l.DeletingAt == null, cancellationToken).ConfigureAwait(false);

    private static CollectionView View(ItemViewer viewer, Collection collection, int count, IReadOnlyList<ItemCard> preview, bool? contains) => new(
        collection.Id,
        collection.Name,
        collection.Kind,
        collection.Kind == CollectionKind.Provider ? collection.ProviderId : null,
        collection.OwnerUserId is null,
        collection.LibraryId,
        CollectionAccess.CanEdit(viewer, collection),
        count,
        preview,
        collection.Kind == CollectionKind.Smart ? SmartCollectionFilter.Parse(collection.FilterJson) : null,
        contains,
        collection.CreatedAt);

    private static string? FilterJsonOf(SmartCollectionFilter? filter)
    {
        if (filter is null || filter.Validate() is not null)
            return null;
        var normalized = filter.Normalized();
        return normalized.Fits() ? normalized.ToJson() : null;
    }

    private static string? ValidName(string? name)
    {
        var trimmed = name?.Trim();
        return trimmed is { Length: > 0 and <= Collection.MaxNameLength } ? trimmed : null;
    }

    private static ItemResult<T> NotFound<T>() => ItemResult<T>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Collection not found.");

    private static ItemResult<T> Forbidden<T>(string message, ProblemText text) =>
        ItemResult<T>.Fail(StatusCodes.Status403Forbidden, ForbiddenCode, message, text);

    private static ItemResult<T> TooLarge<T>() =>
        ItemResult<T>.Fail(StatusCodes.Status400BadRequest, TooLargeCode, $"A collection holds at most {MaxMembers} titles.",
            ProblemText.Of("problems.collection.too_large.limit", ("max", MaxMembers)));

    private static ItemResult<T> NameInvalid<T>()
    {
        var text = ProblemText.Of("problems.collection.name_invalid.length", ("max", Collection.MaxNameLength));
        return ItemResult<T>.Fail(StatusCodes.Status400BadRequest, NameInvalidCode, $"name must have 1 to {Collection.MaxNameLength} characters.", text,
            [new ProblemField("name", text)]);
    }

    private static ItemResult<T> FilterInvalid<T>(SmartCollectionFilter? filter)
    {
        var (message, text) = filter?.Refusal() ?? (filter is null
            ? ("A smart collection needs a filter.", ProblemText.Of("problems.collection.filter_invalid.missing"))
            : ("The filter is too long.", ProblemText.Of("problems.collection.filter_invalid.too_long")));
        return ItemResult<T>.Fail(StatusCodes.Status400BadRequest, FilterInvalidCode, message, text);
    }
}
