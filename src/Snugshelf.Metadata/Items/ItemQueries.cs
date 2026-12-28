using System.Buffers.Text;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata.Items;

/// <summary>
/// Auflösungsklassen des Filters <c>resolution</c> (Plan <c>m2-browse</c>): aus der höchsten nicht entfernten
/// <c>MediaVersion</c> eines Items. Gezählt werden Zeilen oder die Breite, damit beschnittene Filme (3840×1600,
/// 1280×536) in ihrer Klasse landen, mit etwa 5 % Spielraum für krumme Encodes.
/// </summary>
public static class ItemResolutions
{
    public const string Sd = "sd";
    public const string Hd = "hd";
    public const string Uhd = "uhd";

    /// <summary>Ab hier <see cref="Hd"/> (720 Zeilen bzw. 1280 Spalten, je ~5 % darunter).</summary>
    public const int HdHeight = VideoResolutions.HdHeight;
    public const int HdWidth = VideoResolutions.HdWidth;

    /// <summary>Ab hier <see cref="Uhd"/> (2160 Zeilen bzw. 3840 Spalten, je ~5 % darunter).</summary>
    public const int UhdHeight = VideoResolutions.UhdHeight;
    public const int UhdWidth = VideoResolutions.UhdWidth;

    public static bool IsKnown(string value) => value is Sd or Hd or Uhd;
}

/// <summary>Roles of the person filter (D155): <see cref="Cast"/> = acting credits, <see cref="Director"/> = directing credits, none = either.</summary>
public static class PersonRoles
{
    public const string Cast = "cast";
    public const string Director = "director";

    public static bool IsKnown(string value) => value is Cast or Director;

    public static List<CreditKind> KindsOf(string? role) => role switch
    {
        Cast => [CreditKind.Actor],
        Director => [CreditKind.Director],
        _ => [CreditKind.Actor, CreditKind.Director],
    };
}

/// <summary>
/// Abfragen des Rasters (<c>GET /items</c>, <c>GET /items/facets</c>, Plan <c>m2-browse</c>): Filter, Sortierung mit
/// Keyset-Cursor und Facetten. Liest Items nie selbst, sondern bekommt die lesbaren von <see cref="ItemService"/>
/// (User über <c>VisibleItemsFor</c>). Sortierungen laufen über (Wert, Id), <c>NULL</c> in beiden Richtungen zuletzt.
/// </summary>
public static class ItemQueries
{
    /// <summary>Buchstabe der A–Z-Leiste für alles, was nicht mit A bis Z beginnt (Ziffern, Zeichen, andere Schriften).</summary>
    public const string OtherLetter = "#";

    /// <summary>At most this many <c>personId</c> values in one filter.</summary>
    public const int MaxPersonFilters = 10;

    /// <summary>Items mit einer nicht entfernten Version und einer vorhandenen Datei (abspielbar, D122, D123).</summary>
    public static IQueryable<Item> WithPresentFile(SnugshelfDbContext db, IQueryable<Item> items)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(items);
        return items.Where(e => db.MediaVersions.Any(v => v.ItemId == e.Id && v.RemovedAt == null
            && db.MediaFiles.Any(f => f.MediaVersionId == v.Id && f.MissingSince == null)));
    }

    /// <summary>Fehlertext und server text für ungültige Filter, sonst <c>null</c> (400 <c>item.field_invalid</c>).</summary>
    public static (string Message, ProblemText Text)? Validate(ItemQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Resolution is { } resolution && !ItemResolutions.IsKnown(resolution))
            return ($"Unknown resolution '{resolution}' (sd, hd, uhd).", ProblemText.Of("problems.item.field_invalid.resolution", ("value", resolution),
                ("allowed", string.Join(", ", ItemResolutions.Sd, ItemResolutions.Hd, ItemResolutions.Uhd))));
        if (query.Role is { } role && !PersonRoles.IsKnown(role))
            return ($"Unknown role '{role}' (cast, director).", ProblemText.Of("problems.item.field_invalid.role", ("value", role),
                ("allowed", string.Join(", ", PersonRoles.Cast, PersonRoles.Director))));
        if (query.PersonIds is { Count: > MaxPersonFilters })
            return ($"At most {MaxPersonFilters} personId values.", ProblemText.Of("problems.item.field_invalid.too_many_people", ("max", MaxPersonFilters)));
        if (query.StartAt is { } startAt)
        {
            if (Letter(startAt) is null)
                return ($"startAt must be a letter A-Z or '{OtherLetter}'.", ProblemText.Of("problems.item.field_invalid.start_letter", ("other", OtherLetter)));
            if (query.Sort != ItemSort.Title)
                return ("startAt needs sort=title.", ProblemText.Of("problems.item.field_invalid.start_needs_title_sort"));
        }
        return null;
    }

    /// <summary>Normalisierter Buchstabe von <c>startAt</c> (Großbuchstabe oder <see cref="OtherLetter"/>), sonst <c>null</c>.</summary>
    private static string? Letter(string value) =>
        value == OtherLetter ? OtherLetter
        : value.Length == 1 && char.ToUpperInvariant(value[0]) is >= 'A' and <= 'Z' and var c ? c.ToString() : null;

    /// <summary>Alle Filter von <paramref name="query"/> außer Cursor und <c>startAt</c> (gleich für Liste und Facetten).</summary>
    public static IQueryable<Item> Filter(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> items, ItemQuery query)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(query);
        var listed = kinds.WithFlag(ItemKindFlags.Listed);
        items = items.Where(i => listed.Contains(i.Kind));
        if (query.LibraryId is { } libraryId)
            items = items.Where(i => i.LibraryId == libraryId);
        if (query.Kind is { } kind)
            items = items.Where(i => i.Kind == kind);
        if (query.TopLevel)
        {
            var topLevel = kinds.ListedTopLevel();
            items = items.Where(i => topLevel.Contains(i.Kind));
        }
        if (query.ParentId is { } parentId)
            items = items.Where(i => i.ParentId == parentId);
        if (query.Ids is { Count: > 0 } ids)
        {
            var wanted = ids.Distinct().ToList();
            items = items.Where(i => wanted.Contains(i.Id));
        }
        if (!string.IsNullOrWhiteSpace(query.Genre))
        {
            var genreKey = MetadataLinks.Key(query.Genre);
            items = items.Where(i => db.ItemGenres.Any(l => l.ItemId == i.Id && db.Genres.Any(g => g.Id == l.GenreId && g.NameKey == genreKey)));
        }
        if (query.YearFrom is { } from)
            items = items.Where(i => i.Year >= from);
        if (query.YearTo is { } to)
            items = items.Where(i => i.Year <= to);
        if (query.Watched is { } watched)
            items = items.Where(WatchedFilter(db, kinds, viewer, watched));
        if (query.Resolution is { } resolution)
            items = ResolutionFilter(db, items, resolution);
        var userId = viewer.UserId;
        if (query.Favorite is { } favorite)
            items = items.Where(i => db.UserItemStates.Any(s => s.UserId == userId && s.ItemId == i.Id && s.Favorite) == favorite);
        if (query.Watchlist is { } watchlist)
            items = items.Where(i => db.UserItemStates.Any(s => s.UserId == userId && s.ItemId == i.Id && s.WatchlistAddedAt != null) == watchlist);
        if (query.PersonIds is { Count: > 0 } personIds)
        {
            var creditKinds = PersonRoles.KindsOf(query.Role);
            foreach (var personId in personIds.Distinct())
                items = items.Where(i => db.Credits.Any(c => c.ItemId == i.Id && c.PersonId == personId && creditKinds.Contains(c.Kind)));
        }
        return items;
    }

    /// <summary>
    /// Delta filter of <c>updatedSince</c> (D157 (2)): every item whose card may have changed for the viewer after
    /// <paramref name="since"/>. Sources: the item's own <c>UpdatedAt</c> (images move it, <c>SnugshelfDbContext</c>), the
    /// viewer's <c>UserItemState.UpdatedAt</c>, for a season its episodes and for a show its seasons and their episodes (the
    /// same two, also hidden or removed ones, because <c>UnwatchedCount</c> and the visible set depend on them), the show of a
    /// season or episode (show title) and a changed cleanup candidate (<c>DeleteAt</c>). <paramref name="all"/> are the
    /// item rows without any visibility filter, from a direct reader (<c>ItemService</c>).
    /// </summary>
    public static IQueryable<Item> ChangedSince(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> items, IQueryable<Item> all,
        DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(all);
        var userId = viewer.UserId;
        var states = db.UserItemStates.Where(s => s.UserId == userId && s.UpdatedAt > since);
        var candidates = db.CleanupCandidates.Where(c => c.ChangedAt > since);
        var changed = all.Where(c => c.UpdatedAt > since || states.Any(s => s.ItemId == c.Id));
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        return items.Where(i => i.UpdatedAt > since
            || states.Any(s => s.ItemId == i.Id)
            || candidates.Any(c => c.ItemId == i.Id)
            || (groups.Contains(i.Kind) && (changed.Any(e => e.ParentId == i.Id) || all.Any(p => p.Id == i.ParentId && p.UpdatedAt > since)))
            || (series.Contains(i.Kind) && (changed.Any(s => s.ParentId == i.Id)
                || all.Any(s => s.ParentId == i.Id && changed.Any(e => e.ParentId == s.Id))))
            || (entries.Contains(i.Kind) && all.Any(s => s.Id == i.ParentId && all.Any(p => p.Id == s.ParentId && p.UpdatedAt > since))));
    }

    /// <summary>
    /// <see cref="Filter"/> plus the collection filter (<see cref="ItemQuery.CollectionId"/>, D155): members of a collection
    /// the viewer sees (a smart one through its saved filter); an unknown or hidden collection matches nothing.
    /// </summary>
    public static async Task<IQueryable<Item>> FilterAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> items, ItemQuery query,
        CancellationToken cancellationToken)
    {
        var filtered = Filter(db, kinds, viewer, items, query);
        return query.CollectionId is { } collectionId
            ? await CollectionMembers.RestrictAsync(db, kinds, viewer, filtered, collectionId, null, cancellationToken).ConfigureAwait(false)
            : filtered;
    }

    /// <summary>
    /// Gesehen aus dem <c>UserItemState</c> des Aufrufers. Serie und Staffel gelten als gesehen, wenn keine sichtbare
    /// Episode darunter ungesehen ist (<c>UnwatchedCount = 0</c>, dieselbe Zählung wie <c>UserStates</c>).
    /// </summary>
    private static Expression<Func<Item, bool>> WatchedFilter(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, bool watched)
    {
        var userId = viewer.UserId;
        var visible = db.VisibleItemsFor(viewer);
        var progress = kinds.WithFlag(ItemKindFlags.Progress);
        var series = kinds.WithRole(ItemKindRole.Series);
        var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        var unwatched = visible.Where(e => entries.Contains(e.Kind)
            && !db.UserItemStates.Any(s => s.UserId == userId && s.ItemId == e.Id && s.Watched));
        var seasons = visible.Where(s => groups.Contains(s.Kind));
        Expression<Func<Item, bool>> isWatched = i =>
            (progress.Contains(i.Kind) && db.UserItemStates.Any(s => s.UserId == userId && s.ItemId == i.Id && s.Watched))
            || (groups.Contains(i.Kind) && !unwatched.Any(e => e.ParentId == i.Id))
            || (series.Contains(i.Kind) && !unwatched.Any(e => seasons.Any(s => s.Id == e.ParentId && s.ParentId == i.Id)));
        return watched ? isWatched : Expression.Lambda<Func<Item, bool>>(Expression.Not(isWatched.Body), isWatched.Parameters);
    }

    /// <summary>Klasse der höchsten Version (<see cref="ItemResolutions"/>). Items ohne Version (Serie, Staffel) fallen heraus.</summary>
    private static IQueryable<Item> ResolutionFilter(SnugshelfDbContext db, IQueryable<Item> items, string resolution)
    {
        var versions = db.MediaVersions.Where(v => v.RemovedAt == null);
        return resolution switch
        {
            ItemResolutions.Uhd => items.Where(i => versions.Any(v => v.ItemId == i.Id
                && (v.Height >= ItemResolutions.UhdHeight || v.Width >= ItemResolutions.UhdWidth))),
            ItemResolutions.Hd => items.Where(i =>
                versions.Any(v => v.ItemId == i.Id && (v.Height >= ItemResolutions.HdHeight || v.Width >= ItemResolutions.HdWidth))
                && !versions.Any(v => v.ItemId == i.Id && (v.Height >= ItemResolutions.UhdHeight || v.Width >= ItemResolutions.UhdWidth))),
            _ => items.Where(i => versions.Any(v => v.ItemId == i.Id)
                && !versions.Any(v => v.ItemId == i.Id && (v.Height >= ItemResolutions.HdHeight || v.Width >= ItemResolutions.HdWidth))),
        };
    }

    /// <summary>
    /// Eine Seite in der Sortierung von <paramref name="query"/> ab Cursor bzw. <c>startAt</c>. <c>Page = null</c>:
    /// Cursor ungültig (auch einer aus einer anderen Sortierung).
    /// </summary>
    public static Task<(List<Item>? Page, string? Next)> PageAsync(
        SnugshelfDbContext db, ItemViewer viewer, IQueryable<Item> filtered, ItemQuery query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Sort == ItemSort.Title && query.StartAt is { } startAt && Letter(startAt) is { } letter && letter != OtherLetter)
        {
            // Keyset-Anfang: ordinal sortiert (Collation C bzw. BINARY), A bis Z liegen zusammen. „#“ springt an den Anfang.
            filtered = query.Desc
                ? filtered.Where(i => string.Compare(i.SortKey, ((char)(letter[0] + 1)).ToString()) < 0)
                : filtered.Where(i => string.Compare(i.SortKey, letter) >= 0);
        }
        var userId = viewer.UserId;
        return query.Sort switch
        {
            ItemSort.AddedAt => PageAsync(filtered, i => (DateTimeOffset?)i.AddedAt, query, limit, Codecs.Instant, cancellationToken),
            ItemSort.Year => PageAsync(filtered, i => i.Year, query, limit, Codecs.Number, cancellationToken),
            ItemSort.Rating => PageAsync(filtered, i => i.Rating, query, limit, Codecs.Number, cancellationToken),
            // LEFT JOIN statt korrelierter Unterabfrage: EF setzt die Unterabfrage in Select, IS NULL und ORDER BY ein,
            // Postgres prüfte sie je Item zweimal (100.000 Index-Zugriffe bei 50.000 Filmen). Eindeutig über den Schlüssel (UserId, ItemId).
            ItemSort.UserRating => PageAsync(
                from i in filtered
                join s in db.UserItemStates.Where(s => s.UserId == userId) on i.Id equals s.ItemId into states
                from s in states.DefaultIfEmpty()
                select new Row<int?> { Item = i, Key = s == null ? null : s.Rating },
                r => r.Item, r => r.Key, query, limit, Codecs.Number, cancellationToken),
            ItemSort.ReleaseDate => PageAsync(filtered, i => i.ReleaseDate, query, limit, Codecs.Date, cancellationToken),
            ItemSort.WatchlistAddedAt => PageAsync(
                from i in filtered
                join s in db.UserItemStates.Where(s => s.UserId == userId) on i.Id equals s.ItemId into states
                from s in states.DefaultIfEmpty()
                select new Row<DateTimeOffset?> { Item = i, Key = s == null ? null : s.WatchlistAddedAt },
                r => r.Item, r => r.Key, query, limit, Codecs.Instant, cancellationToken),
            _ => PageAsync(filtered, i => i.SortKey, query, limit, Codecs.Text, cancellationToken),
        };
    }

    private static Task<(List<Item>? Page, string? Next)> PageAsync<TKey>(
        IQueryable<Item> items, Expression<Func<Item, TKey>> key, ItemQuery query, int limit, Codec<TKey> codec, CancellationToken cancellationToken) =>
        PageAsync(items, i => i, key, query, limit, codec, cancellationToken);

    /// <summary>Keyset über Zeilen <typeparamref name="TSource"/>, die je ein Item tragen (<paramref name="itemOf"/>), etwa mit einem Join für den Schlüssel.</summary>
    private static async Task<(List<Item>? Page, string? Next)> PageAsync<TSource, TKey>(
        IQueryable<TSource> items, Expression<Func<TSource, Item>> itemOf, Expression<Func<TSource, TKey>> key, ItemQuery query, int limit,
        Codec<TKey> codec, CancellationToken cancellationToken)
    {
        var source = key.Parameters[0];
        var body = key.Body;
        var item = new ParameterReplacer(itemOf.Parameters[0], source).Visit(itemOf.Body);
        var id = Expression.Property(item, nameof(Item.Id));
        var nullable = codec.Nullable;
        Expression IsNull() => Expression.Equal(body, Expression.Constant(null, typeof(TKey)));

        if (query.Cursor is { Length: > 0 } text)
        {
            if (SortCursor.Decode(text) is not { } cursor || cursor.Sort != query.Sort || cursor.Desc != query.Desc
                || (!cursor.IsNull && !codec.TryParse(cursor.Value, out _)) || (cursor.IsNull && !nullable))
                return (null, null);
            var after = Expression.Call(id, GuidCompareTo, Boxed(cursor.Id));
            var idAfter = Expression.GreaterThan(after, Expression.Constant(0));
            Expression predicate;
            if (cursor.IsNull)
            {
                predicate = Expression.AndAlso(IsNull(), idAfter);
            }
            else
            {
                codec.TryParse(cursor.Value, out var value);
                var boxed = Boxed(value);
                var beyond = Beyond(body, boxed, query.Desc);
                var same = Expression.AndAlso(Expression.Equal(body, boxed), idAfter);
                predicate = Expression.OrElse(beyond, same);
                if (nullable)
                    predicate = Expression.OrElse(IsNull(), predicate);
            }
            items = items.Where(Expression.Lambda<Func<TSource, bool>>(predicate, source));
        }

        IOrderedQueryable<TSource> ordered = nullable
            ? items.OrderBy(Expression.Lambda<Func<TSource, bool>>(IsNull(), source))
                .ThenBy(key, query.Desc)
            : items.OrderBy(key, query.Desc);
        var rows = await ordered.ThenBy(Expression.Lambda<Func<TSource, Guid>>(id, source))
            .Select(Expression.Lambda<Func<TSource, Row<TKey>>>(
                Expression.MemberInit(Expression.New(typeof(Row<TKey>)),
                    Expression.Bind(typeof(Row<TKey>).GetProperty(nameof(Row<TKey>.Item))!, item),
                    Expression.Bind(typeof(Row<TKey>).GetProperty(nameof(Row<TKey>.Key))!, body)),
                source))
            .Take(limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        string? next = null;
        if (rows.Count > limit)
        {
            var last = rows[limit - 1];
            next = new SortCursor(query.Sort, query.Desc, last.Key is null, last.Key is { } k ? codec.Format(k) : "", last.Item.Id).Encode();
        }
        return ([.. rows.Take(limit).Select(r => r.Item)], next);
    }

    /// <summary>Hinter dem Cursor-Wert: größer (aufsteigend) bzw. kleiner (absteigend), Texte ordinal über <c>string.Compare</c>.</summary>
    private static BinaryExpression Beyond(Expression key, Expression value, bool desc)
    {
        if (key.Type == typeof(string))
        {
            var compare = Expression.Call(StringCompare, key, value);
            return desc ? Expression.LessThan(compare, Expression.Constant(0)) : Expression.GreaterThan(compare, Expression.Constant(0));
        }
        return desc ? Expression.LessThan(key, value) : Expression.GreaterThan(key, value);
    }

    private static IOrderedQueryable<TSource> OrderBy<TSource, TKey>(this IQueryable<TSource> items, Expression<Func<TSource, TKey>> key, bool desc) =>
        desc ? items.OrderByDescending(key) : items.OrderBy(key);

    private static IOrderedQueryable<TSource> ThenBy<TSource, TKey>(this IOrderedQueryable<TSource> items, Expression<Func<TSource, TKey>> key, bool desc) =>
        desc ? items.ThenByDescending(key) : items.ThenBy(key);

    private sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }

    /// <summary>Wert als Eigenschaft eines Objekts, damit EF ihn als Parameter schickt (nicht als Literal im SQL).</summary>
    private static MemberExpression Boxed<T>(T value) => Expression.Property(Expression.Constant(new Box<T>(value)), nameof(Box<T>.Value));

    private static readonly MethodInfo StringCompare = typeof(string).GetMethod(nameof(string.Compare), [typeof(string), typeof(string)])!;

    private static readonly MethodInfo GuidCompareTo = typeof(Guid).GetMethod(nameof(Guid.CompareTo), [typeof(Guid)])!;

    /// <summary>
    /// Facetten über dieselben Filter wie die Liste: Gesamtzahl, Genres, Tags, Collections und Jahre mit Anzahl (meiste zuerst bzw. neueste
    /// zuerst), Anfangsbuchstaben von <c>SortKey</c> (<see cref="OtherLetter"/> zuerst, dann A bis Z, nur mit Treffern).
    /// </summary>
    public static async Task<ItemFacets> FacetsAsync(SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IQueryable<Item> filtered, ItemQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(query);
        var total = await filtered.CountAsync(cancellationToken).ConfigureAwait(false);
        var genres = await NamesAsync(filtered, db.ItemGenres.Join(db.Genres, l => l.GenreId, g => g.Id,
            (l, g) => new NameLink { ItemId = l.ItemId, Id = g.Id, Name = g.Name }), cancellationToken).ConfigureAwait(false);
        var tags = await NamesAsync(filtered, db.ItemTags.Join(db.Tags, l => l.TagId, g => g.Id,
            (l, g) => new NameLink { ItemId = l.ItemId, Id = g.Id, Name = g.Name }), cancellationToken).ConfigureAwait(false);
        var rulesScope = query.FacetScope == ItemFacetScope.Rules;
        var linked = await NamesAsync(filtered, db.ItemCollections.Join(CollectionAccess.Listed(db, viewer, rulesScope), l => l.CollectionId, g => g.Id,
            (l, g) => new NameLink { ItemId = l.ItemId, Id = g.Id, Name = g.Name }), cancellationToken).ConfigureAwait(false);
        var smart = await CollectionMembers.SmartCountsAsync(db, kinds, viewer, filtered, query.LibraryId, rulesScope, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<FacetCount> collections = [.. linked.Concat(smart).OrderByDescending(g => g.Count).ThenBy(g => g.Value, StringComparer.Ordinal)];
        var years = await filtered.Where(i => i.Year != null).GroupBy(i => i.Year!.Value).Select(g => new { Year = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var firsts = await filtered.GroupBy(i => i.SortKey.Substring(0, 1)).Select(g => new { First = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var letters = firsts
            .GroupBy(f => f.First is [>= 'A' and <= 'Z'] ? f.First : OtherLetter, StringComparer.Ordinal)
            .Select(g => new FacetCount(g.Key, g.Sum(x => x.Count)))
            .OrderBy(f => f.Value == OtherLetter ? 0 : 1).ThenBy(f => f.Value, StringComparer.Ordinal)
            .ToList();
        return new ItemFacets(
            total,
            genres,
            [.. years.OrderByDescending(y => y.Year).Select(y => new FacetCount(y.Year.ToString(CultureInfo.InvariantCulture), y.Count))],
            letters,
            tags,
            collections);
    }

    private sealed class NameLink
    {
        public Guid ItemId { get; init; }

        public Guid Id { get; init; }

        public required string Name { get; init; }
    }

    /// <summary>Namen (Genre, Tag, Collection) der gefilterten Items mit Anzahl, meiste zuerst, bei Gleichstand nach Name.</summary>
    private static async Task<IReadOnlyList<FacetCount>> NamesAsync(IQueryable<Item> filtered, IQueryable<NameLink> links, CancellationToken cancellationToken)
    {
        var counts = await (from i in filtered
                            join n in links on i.Id equals n.ItemId
                            group n by new { n.Id, n.Name } into grp
                            select new { grp.Key.Name, Count = grp.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. counts.OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.Ordinal).Select(g => new FacetCount(g.Name, g.Count))];
    }

    private sealed class Box<T>(T value)
    {
        public T Value { get; } = value;
    }

    private sealed class Row<TKey>
    {
        public Item Item { get; init; } = null!;

        public TKey Key { get; init; } = default!;
    }

    /// <summary>Text des Cursor-Werts je Sortierung, invariant.</summary>
    private sealed record Codec<TKey>(bool Nullable, Func<TKey, string> Format, Codec<TKey>.Parser TryParseValue)
    {
        public delegate bool Parser(string text, out TKey value);

        public bool TryParse(string text, out TKey value) => TryParseValue(text, out value);
    }

    private static class Codecs
    {
        public static readonly Codec<string> Text = new(false, v => v, (string t, out string v) =>
        {
            v = t;
            return true;
        });

        public static readonly Codec<int?> Number = new(true, v => v!.Value.ToString(CultureInfo.InvariantCulture), (string t, out int? v) =>
        {
            var ok = int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n);
            v = n;
            return ok;
        });

        public static readonly Codec<DateOnly?> Date = new(true, v => v!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), (string t, out DateOnly? v) =>
        {
            var ok = DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
            v = d;
            return ok;
        });

        public static readonly Codec<DateTimeOffset?> Instant = new(false, v => v!.Value.UtcTicks.ToString(CultureInfo.InvariantCulture), (string t, out DateTimeOffset? v) =>
        {
            var ok = long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.UtcTicks;
            v = ok ? new DateTimeOffset(ticks, TimeSpan.Zero) : null;
            return ok;
        });
    }

    /// <summary>
    /// Cursor = letzte Zeile der Seite: Sortierung, Richtung, Null-Flag, Id und Wert (zuletzt, darf alles enthalten),
    /// Base64Url. Ein Cursor gilt nur für dieselbe Sortierung und Richtung.
    /// </summary>
    private sealed record SortCursor(ItemSort Sort, bool Desc, bool IsNull, string Value, Guid Id)
    {
        private const char Separator = '\u001f';

        public string Encode() => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(string.Join(Separator,
            ((int)Sort).ToString(CultureInfo.InvariantCulture), Desc ? "1" : "0", IsNull ? "1" : "0", Id.ToString("N"), Value)));

        public static SortCursor? Decode(string text)
        {
            try
            {
                var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split(Separator, 5);
                if (parts.Length != 5 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var sort)
                    || !Enum.IsDefined((ItemSort)sort) || parts[1] is not ("0" or "1") || parts[2] is not ("0" or "1")
                    || !Guid.TryParseExact(parts[3], "N", out var id))
                    return null;
                return new SortCursor((ItemSort)sort, parts[1] == "1", parts[2] == "1", parts[4], id);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
