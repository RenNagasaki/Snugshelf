using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Data.History;

namespace Snugshelf.Data.Items;

/// <summary>
/// <c>PUT /items/{id}/state</c> (Plan <c>m2-state</c>, D28 „Manual“, D31). Gesehen legt je Übergang ein
/// <c>PlayEvent(Origin=Manual)</c> an, Ungesehen löscht das letzte <c>Manual</c>-Event des Users am Item (Session- und
/// Import-Events bleiben), danach <see cref="IPlayCountRebuilder"/> in derselben Transaktion. Bei Serie und Staffel wirkt
/// <c>watched</c> auf alle sichtbaren Episoden darunter (höchstens <see cref="MaxEpisodes"/>), <c>favorite</c> und
/// <c>rating</c> auf den Container selbst. Ein Konflikt beim gleichzeitigen ersten Anlegen (zwei Tabs) oder am
/// Concurrency Token wird einmal neu gelesen und angewendet. Nach dem Commit ein <see cref="ItemStateChangedEvent"/>.
/// </summary>
public sealed class UserItemStateService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IPlayCountRebuilder rebuilder,
    IEventBus bus,
    IItemKinds kinds,
    TimeProvider time) : IUserItemStateService
{
    /// <summary>Höchstzahl Episoden je Aufruf (Serie/Staffel), darüber 400 <c>item.state_too_large</c>.</summary>
    public const int MaxEpisodes = 5000;

    private sealed record Applied(StateResult Result, IReadOnlyList<Guid> ChangedItemIds);

    public async Task<StateResult> SetAsync(ItemViewer viewer, Guid itemId, StatePatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(patch);
        if (patch.Rating is { } rating && (rating < 0 || rating > 100))
            return Fail(400, UserStateErrors.Invalid, "The rating must be between 0 and 100.",
                ProblemText.Of("problems.item.state_invalid.rating_range", ("min", 0), ("max", 100)), "rating");
        if (patch.Rating is not null && patch.ClearRating == true)
            return Fail(400, UserStateErrors.Invalid, "Set either rating or clearRating, not both.",
                ProblemText.Of("problems.item.state_invalid.rating_and_clear"), "rating");

        for (var attempt = 1; ; attempt++)
        {
            Applied applied;
            try
            {
                applied = await ApplyAsync(viewer, itemId, patch, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt == 1)
            {
                // Zwei Tabs legen dieselbe Zeile an oder ändern sie gleichzeitig: einmal frisch lesen und erneut anwenden.
                continue;
            }
            if (applied.ChangedItemIds.Count > 0)
                bus.Publish(new ItemStateChangedEvent(viewer.UserId, applied.ChangedItemIds));
            return applied.Result;
        }
    }

    private static StateResult Fail(int status, string code, string message, ProblemText? text = null, string? field = null) =>
        new(null, status, code, message, text, field is null || text is null ? null : [new ProblemField(field, text)]);

    private async Task<Applied> ApplyAsync(ItemViewer viewer, Guid itemId, StatePatch patch, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var visible = db.VisibleItemsFor(viewer);
        var item = await visible.FirstOrDefaultAsync(i => i.Id == itemId, cancellationToken).ConfigureAwait(false);
        if (item is null || kinds.Describe(item.Kind) is not { } descriptor || !Writable(descriptor))
            return new Applied(Fail(404, ItemErrors.NotFound, "Item not found."), []);

        var (targets, containers) = patch.Watched is null
            ? ([], [])
            : await WatchTargetsAsync(visible, item, descriptor.Role, cancellationToken).ConfigureAwait(false);
        if (targets.Count > MaxEpisodes)
            return new Applied(Fail(400, UserStateErrors.TooLarge,
                $"Watched applies to at most {MaxEpisodes} episodes per request.",
                ProblemText.Of("problems.item.state_too_large.episodes", ("max", MaxEpisodes))), []);

        var userId = viewer.UserId;
        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var keys = targets.Append(item.Id).Distinct().ToList();
        var rows = await db.UserItemStates.Where(s => s.UserId == userId && keys.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, cancellationToken).ConfigureAwait(false);
        UserItemState Row(Guid id)
        {
            if (!rows.TryGetValue(id, out var row))
            {
                row = new UserItemState { UserId = userId, ItemId = id };
                db.UserItemStates.Add(row);
                rows[id] = row;
            }
            return row;
        }

        // Erst die Events speichern (der Neuaufbau zählt gespeicherte Events), dann die Zeilen nur einmal schreiben: der
        // Neuaufbau sieht sie ungespeichert (Local), so wird jede neue Zeile mit ihrem Endstand eingefügt.
        var watchedChanged = new List<Guid>();
        if (patch.Watched == true)
        {
            watchedChanged.AddRange(targets.Where(id => !(rows.TryGetValue(id, out var row) && row.Watched)));
            db.PlayEvents.AddRange(watchedChanged.Select(id =>
                new PlayEvent { UserId = userId, ItemId = id, PlayedAt = now, Origin = PlayOrigin.Manual }));
            if (watchedChanged.Count > 0)
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            foreach (var id in watchedChanged)
            {
                var row = Row(id);
                row.Watched = true;
                row.WatchedChangedAt = now;
                row.PositionTicks = 0;
            }
        }
        else if (patch.Watched == false)
        {
            watchedChanged.AddRange(targets.Where(id => rows.TryGetValue(id, out var row) && row.Watched));
            if (watchedChanged.Count > 0)
            {
                var manual = await db.PlayEvents.AsNoTracking()
                    .Where(e => e.UserId == userId && e.ItemId != null && watchedChanged.Contains(e.ItemId.Value) && e.Origin == PlayOrigin.Manual)
                    .Select(e => new { e.Id, e.ItemId, e.PlayedAt })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                var last = manual.GroupBy(e => e.ItemId)
                    .Select(g => g.OrderByDescending(e => e.PlayedAt).ThenByDescending(e => e.Id).First().Id)
                    .ToList();
                if (last.Count > 0)
                    await db.PlayEvents.Where(e => last.Contains(e.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            foreach (var id in watchedChanged)
            {
                rows[id].Watched = false;
                rows[id].WatchedChangedAt = now;
            }
        }

        var changed = new HashSet<Guid>(watchedChanged);
        rows.TryGetValue(item.Id, out var own);
        if (patch.Favorite is { } favorite && (own?.Favorite ?? false) != favorite)
        {
            Row(item.Id).Favorite = favorite;
            changed.Add(item.Id);
        }
        if (patch.Watchlist is { } watchlist && (own?.WatchlistAddedAt is not null) != watchlist)
        {
            Row(item.Id).WatchlistAddedAt = watchlist ? now : null;
            changed.Add(item.Id);
        }
        if (patch.ClearRating == true && own?.Rating is not null)
        {
            own.Rating = null;
            changed.Add(item.Id);
        }
        else if (patch.Rating is { } rating && own?.Rating != rating)
        {
            Row(item.Id).Rating = rating;
            changed.Add(item.Id);
        }

        if (watchedChanged.Count > 0)
        {
            await rebuilder.RebuildAsync(db, [userId], watchedChanged, cancellationToken).ConfigureAwait(false);
            // Staffel und Serie darüber: ihre Zahl ungesehener Episoden hat sich geändert.
            changed.UnionWith(containers);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

        var state = (await UserStates.LoadAsync(db, kinds, viewer, [item], cancellationToken).ConfigureAwait(false))[item.Id];
        return new Applied(new StateResult(state, 200), [.. changed]);
    }

    /// <summary>
    /// State writes need <see cref="ItemKindFlags.Progress"/> on the item, or a container role whose watched cascade reaches
    /// entries (D165); a kind without descriptor or a clip answers 404 as before.
    /// </summary>
    private static bool Writable(ItemKindDescriptor descriptor) =>
        descriptor.Flags.HasFlag(ItemKindFlags.Progress) || descriptor.Role.IsContainer();

    /// <summary>
    /// Ziele von <c>watched</c> und die Container darüber, deren Zahl ungesehener Episoden sich ändert (Rollen, D165).
    /// Standalone/Entry: das Item selbst. Group/Series: die sichtbaren Entries darunter (eine mehr als die Grenze, um sie zu erkennen). Bei der
    /// Serie erst die sichtbaren Staffeln, dann deren Episoden: der Join zweier gefilterter Abfragen brauchte unter
    /// Postgres ohne Statistik 2,4 s für 5.000 Episoden.
    /// </summary>
    private async Task<(List<Guid> Targets, List<Guid> Containers)> WatchTargetsAsync(
        IQueryable<Item> visible, Item item, ItemKindRole role, CancellationToken cancellationToken)
    {
        var id = item.Id;
        var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
        switch (role)
        {
            case ItemKindRole.Standalone:
                return ([id], []);
            case ItemKindRole.SeriesEntry:
            {
                if (item.ParentId is not { } seasonId)
                    return ([id], []);
                var show = await visible.Where(s => s.Id == seasonId).Select(s => s.ParentId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                return ([id], show is { } showId ? [seasonId, showId] : [seasonId]);
            }
            case ItemKindRole.SeriesGroup:
            {
                var episodes = await visible.Where(e => entries.Contains(e.Kind) && e.ParentId == id).Select(e => e.Id)
                    .Take(MaxEpisodes + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
                return (episodes, item.ParentId is { } showId ? [id, showId] : [id]);
            }
            default:
            {
                var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
                var seasons = await visible.Where(s => groups.Contains(s.Kind) && s.ParentId == id).Select(s => s.Id)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                var episodes = await visible.Where(e => entries.Contains(e.Kind) && e.ParentId != null && seasons.Contains(e.ParentId.Value))
                    .Select(e => e.Id).Take(MaxEpisodes + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
                return (episodes, [id, .. seasons]);
            }
        }
    }
}
