using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Metadata.Items;

namespace Snugshelf.Metadata.Playlists;

/// <summary>Eintrag in <c>GET /playlists</c>: Zahl der Einträge, die der User gerade sieht.</summary>
public sealed record PlaylistSummary(Guid Id, string Name, int EntryCount, DateTimeOffset UpdatedAt);

/// <summary>Ein sichtbarer Eintrag als Karte, <see cref="EntryId"/> für Entfernen und Umsortieren.</summary>
public sealed record PlaylistEntryView(Guid EntryId, ItemCard Item);

/// <summary>Eine Playlist mit den Einträgen, die der User gerade sieht, in ihrer Reihenfolge.</summary>
public sealed record PlaylistView(Guid Id, string Name, long Version, DateTimeOffset UpdatedAt, IReadOnlyList<PlaylistEntryView> Entries);

/// <summary><c>POST /playlists</c>: Name 1 bis 100 Zeichen nach Trim, optional erste Items.</summary>
public sealed record PlaylistCreate(string? Name, IReadOnlyList<Guid>? ItemIds);

/// <summary><c>PUT /playlists/{id}</c>: Umbenennen mit der gelesenen <see cref="PlaylistView.Version"/>.</summary>
public sealed record PlaylistRename(string? Name, long Version);

/// <summary><c>POST /playlists/{id}/items</c>: anhängen.</summary>
public sealed record PlaylistItemsAdd(IReadOnlyList<Guid>? ItemIds);

/// <summary><c>PUT /playlists/{id}/order</c>: genau die sichtbaren Einträge in neuer Reihenfolge.</summary>
public sealed record PlaylistOrder(IReadOnlyList<Guid>? EntryIds);

/// <summary>
/// Playlists je User (D123), nur die eigenen (fremde oder unbekannte → 404 <c>playlist.not_found</c>). Filme und Episoden
/// kommen so in die Liste, Serie und Staffel werden beim Hinzufügen zu ihren sichtbaren Episoden mit Datei, in (Staffel,
/// Folge)-Reihenfolge, Specials zuletzt. Ein Item steht je Playlist höchstens einmal, schon vorhandene überspringt das
/// Hinzufügen. Höchstens <see cref="Playlist.MaxEntries"/> Einträge. Items nur über <c>VisibleItemsFor</c>: Beim Lesen
/// fallen unsichtbare Einträge weg, bleiben aber gespeichert. Jede Änderung setzt <see cref="Playlist.UpdatedAt"/>, so
/// erkennt <see cref="Playlist.Version"/> gleichzeitige Änderungen (409 <c>playlist.conflict</c>).
/// </summary>
public sealed class PlaylistService(IDbContextFactory<SnugshelfDbContext> contexts, ItemService items, IItemKinds kinds, TimeProvider time)
{
    public const string NotFoundCode = "playlist.not_found";
    public const string EntryNotFoundCode = "playlist.entry_not_found";
    public const string TooLargeCode = "playlist.too_large";
    public const string ConflictCode = "playlist.conflict";
    public const string OrderInvalidCode = "playlist.order_invalid";
    public const string RequestInvalidCode = "request.invalid";

    public async Task<IReadOnlyList<PlaylistSummary>> ListAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        var own = db.Playlists.AsNoTracking().Where(p => p.UserId == userId);
        var playlists = await own.OrderByDescending(p => p.UpdatedAt).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Name, p.UpdatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var ownIds = own.Select(p => p.Id);
        var counts = await (from e in db.PlaylistEntries
                            join i in db.VisibleItemsFor(viewer) on e.ItemId equals i.Id
                            where ownIds.Contains(e.PlaylistId)
                            group e by e.PlaylistId into g
                            select new { PlaylistId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(c => c.PlaylistId, c => c.Count, cancellationToken).ConfigureAwait(false);
        return [.. playlists.Select(p => new PlaylistSummary(p.Id, p.Name, counts.GetValueOrDefault(p.Id), p.UpdatedAt))];
    }

    public async Task<ItemResult<PlaylistView>> GetAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var playlist = await OwnAsync(db, viewer, id, cancellationToken).ConfigureAwait(false);
        return playlist is null ? NotFound<PlaylistView>() : Ok(await ViewAsync(db, viewer, playlist, cancellationToken).ConfigureAwait(false));
    }

    public async Task<ItemResult<PlaylistView>> CreateAsync(ItemViewer viewer, PlaylistCreate input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(input);
        if (ValidName(input.Name) is not { } name)
            return NameInvalid<PlaylistView>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var playlist = new Playlist { UserId = viewer.UserId, Name = name, CreatedAt = now, UpdatedAt = now };
        db.Playlists.Add(playlist);
        if (input.ItemIds is { Count: > 0 } itemIds
            && await AppendAsync(db, viewer, playlist, itemIds, now, cancellationToken).ConfigureAwait(false) is { } failed)
            return failed;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ItemResult<PlaylistView>(await ViewAsync(db, viewer, playlist, cancellationToken).ConfigureAwait(false), StatusCodes.Status201Created);
    }

    public Task<ItemResult<PlaylistView>> RenameAsync(ItemViewer viewer, Guid id, PlaylistRename input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (ValidName(input.Name) is not { } name)
            return Task.FromResult(NameInvalid<PlaylistView>());
        return ChangeAsync(viewer, id, (_, playlist, _) =>
        {
            if (playlist.Version != input.Version)
                return Task.FromResult<ItemResult<PlaylistView>?>(Conflict<PlaylistView>());
            playlist.Name = name;
            return Task.FromResult<ItemResult<PlaylistView>?>(null);
        }, cancellationToken);
    }

    public async Task<ItemResult<bool>> DeleteAsync(ItemViewer viewer, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var userId = viewer.UserId;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.PlaylistEntries.Where(e => db.Playlists.Any(p => p.Id == e.PlaylistId && p.Id == id && p.UserId == userId))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await db.Playlists.Where(p => p.Id == id && p.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return deleted == 0 ? NotFound<bool>() : new ItemResult<bool>(true, StatusCodes.Status204NoContent);
    }

    public Task<ItemResult<PlaylistView>> AddItemsAsync(ItemViewer viewer, Guid id, PlaylistItemsAdd input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.ItemIds is not { } itemIds)
            return Task.FromResult(ItemResult<PlaylistView>.Fail(StatusCodes.Status400BadRequest, RequestInvalidCode, "itemIds is required.",
                ProblemText.Of("problems.request.invalid.playlists_items_required")));
        return ChangeAsync(viewer, id, (db, playlist, ct) => AppendAsync(db, viewer, playlist, itemIds, time.GetUtcNow(), ct), cancellationToken);
    }

    public async Task<ItemResult<bool>> RemoveEntryAsync(ItemViewer viewer, Guid id, Guid entryId, CancellationToken cancellationToken)
    {
        var result = await ChangeAsync(viewer, id, async (db, playlist, ct) =>
        {
            var entry = await db.PlaylistEntries.SingleOrDefaultAsync(e => e.Id == entryId && e.PlaylistId == playlist.Id, ct).ConfigureAwait(false);
            if (entry is null)
                return ItemResult<PlaylistView>.Fail(StatusCodes.Status404NotFound, EntryNotFoundCode, "Playlist entry not found.");
            db.PlaylistEntries.Remove(entry);
            return null;
        }, cancellationToken, withView: false).ConfigureAwait(false);
        return result.Code is null ? new ItemResult<bool>(true, StatusCodes.Status204NoContent) : ItemResult<bool>.Fail(result);
    }

    /// <summary>
    /// Neue Reihenfolge der sichtbaren Einträge. Unsichtbare behalten ihren Platz zwischen ihnen, danach wird von 0 an
    /// durchnummeriert. Andere Einträge als genau die sichtbaren → 400 <c>playlist.order_invalid</c>.
    /// </summary>
    public Task<ItemResult<PlaylistView>> ReorderAsync(ItemViewer viewer, Guid id, PlaylistOrder input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ChangeAsync(viewer, id, async (db, playlist, ct) =>
        {
            var entries = await db.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position).ThenBy(e => e.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            var entryItems = entries.Select(e => e.ItemId).ToList();
            var visible = (await db.VisibleItemsFor(viewer).Where(i => entryItems.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct).ConfigureAwait(false))
                .ToHashSet();
            var shown = entries.Where(e => visible.Contains(e.ItemId)).ToList();
            var order = input.EntryIds ?? [];
            if (order.Count != shown.Count || order.Distinct().Count() != order.Count || !shown.All(e => order.Contains(e.Id)))
                return ItemResult<PlaylistView>.Fail(StatusCodes.Status400BadRequest, OrderInvalidCode, "entryIds must list every visible entry exactly once.");
            var byId = shown.ToDictionary(e => e.Id);
            var next = 0;
            var arranged = entries.Select(e => visible.Contains(e.ItemId) ? byId[order[next++]] : e).ToList();
            for (var position = 0; position < arranged.Count; position++)
                arranged[position].Position = position;
            return null;
        }, cancellationToken);
    }

    /// <summary>
    /// Lädt die eigene Playlist, wendet <paramref name="change"/> an (Ergebnis ≠ <c>null</c> bricht ab), setzt
    /// <see cref="Playlist.UpdatedAt"/> und speichert. Ein gleichzeitiger Schreiber → 409 <c>playlist.conflict</c>.
    /// </summary>
    private async Task<ItemResult<PlaylistView>> ChangeAsync(ItemViewer viewer, Guid id,
        Func<SnugshelfDbContext, Playlist, CancellationToken, Task<ItemResult<PlaylistView>?>> change, CancellationToken cancellationToken, bool withView = true)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var playlist = await OwnAsync(db, viewer, id, cancellationToken, tracking: true).ConfigureAwait(false);
        if (playlist is null)
            return NotFound<PlaylistView>();
        if (await change(db, playlist, cancellationToken).ConfigureAwait(false) is { } failed)
            return failed;
        playlist.UpdatedAt = time.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return Conflict<PlaylistView>();
        }
        return withView ? Ok(await ViewAsync(db, viewer, playlist, cancellationToken).ConfigureAwait(false)) : new ItemResult<PlaylistView>(null, StatusCodes.Status200OK);
    }

    /// <summary>Hängt die aufgelösten Items an (im Kontext, ungespeichert). Fehler: 404 unbekanntes Item, 400 zu viele.</summary>
    private async Task<ItemResult<PlaylistView>?> AppendAsync(SnugshelfDbContext db, ItemViewer viewer, Playlist playlist,
        IReadOnlyList<Guid> itemIds, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (itemIds.Count > Playlist.MaxEntries)
            return TooLarge();
        if (await ResolveAsync(db, viewer, itemIds, cancellationToken).ConfigureAwait(false) is not { } resolved)
            return ItemResult<PlaylistView>.Fail(StatusCodes.Status404NotFound, ItemErrors.NotFound, "Item not found.");
        var existing = await db.PlaylistEntries.Where(e => e.PlaylistId == playlist.Id).Select(e => new { e.ItemId, e.Position })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var present = existing.Select(e => e.ItemId).ToHashSet();
        var added = resolved.Where(present.Add).ToList();
        if (existing.Count + added.Count > Playlist.MaxEntries)
            return TooLarge();
        var position = existing.Count == 0 ? 0 : existing.Max(e => e.Position) + 1;
        foreach (var itemId in added)
            db.PlaylistEntries.Add(new PlaylistEntry { PlaylistId = playlist.Id, ItemId = itemId, Position = position++, AddedAt = now });
        return null;
    }

    /// <summary>Filme und Episoden direkt, Serie und Staffel als ihre Episoden mit Datei. <c>null</c>, wenn ein Item fehlt.</summary>
    private async Task<List<Guid>?> ResolveAsync(SnugshelfDbContext db, ItemViewer viewer, IReadOnlyList<Guid> itemIds, CancellationToken cancellationToken)
    {
        var visible = db.VisibleItemsFor(viewer);
        var ids = itemIds.Distinct().ToList();
        var found = await visible.Where(i => ids.Contains(i.Id)).Select(i => new { i.Id, i.Kind })
            .ToDictionaryAsync(i => i.Id, i => i.Kind, cancellationToken).ConfigureAwait(false);
        if (found.Count != ids.Count || found.Values.Any(k => !kinds.Has(k, ItemKindFlags.Listed)))
            return null;
        var shows = found.Where(f => kinds.RoleOf(f.Value) == ItemKindRole.Series).Select(f => (Guid?)f.Key).ToList();
        var seasonIds = found.Where(f => kinds.RoleOf(f.Value) == ItemKindRole.SeriesGroup).Select(f => f.Key).ToList();
        var expanded = new Dictionary<Guid, List<Guid>>();
        if (shows.Count > 0 || seasonIds.Count > 0)
        {
            var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
            var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
            var seasons = await visible.Where(s => groups.Contains(s.Kind) && (shows.Contains(s.ParentId) || seasonIds.Contains(s.Id)))
                .Select(s => new { s.Id, s.ParentId, s.IndexNumber }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var allSeasons = seasons.Select(s => (Guid?)s.Id).ToList();
            var episodes = await ItemQueries.WithPresentFile(db, visible).Where(e => entries.Contains(e.Kind) && allSeasons.Contains(e.ParentId))
                .Select(e => new { e.Id, e.ParentId, e.IndexNumber }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var seasonOf = seasons.ToDictionary(s => s.Id);
            var ordered = episodes
                .Select(e => (e.Id, Season: seasonOf[e.ParentId!.Value], e.IndexNumber))
                .OrderBy(e => e.Season.IndexNumber == 0)
                .ThenBy(e => e.Season.IndexNumber ?? int.MaxValue)
                .ThenBy(e => e.IndexNumber ?? int.MaxValue)
                .ThenBy(e => e.Id)
                .ToList();
            foreach (var season in seasonIds)
                expanded[season] = [.. ordered.Where(e => e.Season.Id == season).Select(e => e.Id)];
            foreach (var show in shows)
                expanded[show!.Value] = [.. ordered.Where(e => e.Season.ParentId == show).Select(e => e.Id)];
        }
        var result = new List<Guid>();
        foreach (var id in itemIds)
        {
            if (expanded.TryGetValue(id, out var episodeIds))
                result.AddRange(episodeIds);
            else
                result.Add(id);
        }
        return result;
    }

    private async Task<PlaylistView> ViewAsync(SnugshelfDbContext db, ItemViewer viewer, Playlist playlist, CancellationToken cancellationToken)
    {
        var entries = await db.PlaylistEntries.AsNoTracking().Where(e => e.PlaylistId == playlist.Id).OrderBy(e => e.Position).ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.ItemId }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var entryOf = entries.ToDictionary(e => e.ItemId, e => e.Id);
        var cards = await items.CardsAsync(viewer, [.. entries.Select(e => e.ItemId)], cancellationToken).ConfigureAwait(false);
        return new PlaylistView(playlist.Id, playlist.Name, playlist.Version, playlist.UpdatedAt,
            [.. cards.Select(c => new PlaylistEntryView(entryOf[c.Id], c))]);
    }

    private static Task<Playlist?> OwnAsync(SnugshelfDbContext db, ItemViewer viewer, Guid id, CancellationToken cancellationToken, bool tracking = false)
    {
        var userId = viewer.UserId;
        var playlists = tracking ? db.Playlists : db.Playlists.AsNoTracking();
        return playlists.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, cancellationToken);
    }

    private static string? ValidName(string? name) =>
        name?.Trim() is { Length: > 0 and <= Playlist.MaxNameLength } trimmed ? trimmed : null;

    private static ItemResult<T> Ok<T>(T value) => new(value, StatusCodes.Status200OK);

    private static ItemResult<T> NotFound<T>() => ItemResult<T>.Fail(StatusCodes.Status404NotFound, NotFoundCode, "Playlist not found.");

    private static ItemResult<T> Conflict<T>() => ItemResult<T>.Fail(StatusCodes.Status409Conflict, ConflictCode, "The playlist was changed in the meantime.");

    private static ItemResult<T> NameInvalid<T>()
    {
        var text = ProblemText.Of("problems.request.invalid.playlists_name_length", ("max", Playlist.MaxNameLength));
        return ItemResult<T>.Fail(StatusCodes.Status400BadRequest, RequestInvalidCode, $"name must have 1 to {Playlist.MaxNameLength} characters.", text,
            [new ProblemField("name", text)]);
    }

    private static ItemResult<PlaylistView> TooLarge() =>
        ItemResult<PlaylistView>.Fail(StatusCodes.Status400BadRequest, TooLargeCode, $"A playlist holds at most {Playlist.MaxEntries} entries.",
            ProblemText.Of("problems.playlist.too_large.limit", ("max", Playlist.MaxEntries)));
}
