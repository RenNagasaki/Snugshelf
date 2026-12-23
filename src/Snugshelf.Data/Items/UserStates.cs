using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Problems;

namespace Snugshelf.Data.Items;

/// <summary>
/// Benutzerstatus eines Items, wie jede Item-Antwort ihn trägt (M2 Welle 0b). <see cref="UnwatchedCount"/> nur bei Serie
/// und Staffel: sichtbare, nicht gesehene Episoden darunter.
/// </summary>
public sealed record UserStateView(
    bool Watched,
    int PlayCount,
    bool Favorite,
    int? Rating,
    DateTimeOffset? LastPlayedAt,
    long PositionTicks,
    int? UnwatchedCount,
    bool Watchlist = false)
{
    public static UserStateView Empty { get; } = new(false, 0, false, null, null, 0, null);
}

/// <summary>
/// <c>PUT /items/{id}/state</c>: <c>null</c> = unverändert. <see cref="Rating"/> 0 bis 100, <see cref="ClearRating"/>
/// entfernt die Bewertung, beides zusammen → 400 <c>item.state_invalid</c>. <see cref="Watchlist"/> setzt oder nimmt das
/// Item selbst von der Merkliste (D122), auch bei Serie und Staffel nur das Item.
/// </summary>
public sealed record StatePatch(bool? Watched, bool? Favorite, int? Rating, bool? ClearRating, bool? Watchlist = null);

/// <summary>Ergebnis von <see cref="IUserItemStateService.SetAsync"/>: neuer Status oder Fehlercode samt HTTP-Status, Text und Feldern (D173).</summary>
public sealed record StateResult(
    UserStateView? State, int Status, string? Code = null, string? Message = null, ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null)
    : IProblemOutcome;

/// <summary>
/// Schreiben des Benutzerstatus (D28 „Manual“, D31): Gesehen/Ungesehen samt <c>PlayEvent</c>, Favorit, Bewertung, bei
/// Serie und Staffel für alle sichtbaren Episoden. Item nur über <c>VisibleItemsFor</c>. Umsetzung Plan <c>m2-state</c>.
/// </summary>
public interface IUserItemStateService
{
    Task<StateResult> SetAsync(ItemViewer viewer, Guid itemId, StatePatch patch, CancellationToken cancellationToken);
}

/// <summary>Fehlercodes des Benutzerstatus (Texte im Bereich <c>item-state</c> der WebUI).</summary>
public static class UserStateErrors
{
    public const string Invalid = "item.state_invalid";
    public const string TooLarge = "item.state_too_large";
}

/// <summary>Liest <see cref="UserStateView"/> für mehrere Items eines Users in wenigen Abfragen.</summary>
public static class UserStates
{
    private sealed record Count(Guid Id, int Value);

    public static async Task<IReadOnlyDictionary<Guid, UserStateView>> LoadAsync(
        SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyCollection<Item> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(items);
        var result = new Dictionary<Guid, UserStateView>();
        if (items.Count == 0)
            return result;
        var ids = items.Select(i => i.Id).ToList();
        var userId = viewer.UserId;
        var rows = await db.UserItemStates.AsNoTracking().Where(s => s.UserId == userId && ids.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, cancellationToken).ConfigureAwait(false);

        var seasons = items.Where(i => kinds.RoleOf(i.Kind) == ItemKindRole.SeriesGroup).Select(i => i.Id).ToList();
        var shows = items.Where(i => kinds.RoleOf(i.Kind) == ItemKindRole.Series).Select(i => i.Id).ToList();
        var unwatched = new Dictionary<Guid, int>();
        if (seasons.Count > 0 || shows.Count > 0)
        {
            var visible = db.VisibleItemsFor(viewer);
            var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
            var episodes = visible.Where(e => entries.Contains(e.Kind)
                && !db.UserItemStates.Any(s => s.UserId == userId && s.ItemId == e.Id && s.Watched));
            var bySeason = await episodes.Where(e => e.ParentId != null && seasons.Contains(e.ParentId.Value))
                .GroupBy(e => e.ParentId!.Value).Select(g => new Count(g.Key, g.Count()))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var byShow = await (from e in episodes
                                join s in visible on e.ParentId equals s.Id
                                where s.ParentId != null && shows.Contains(s.ParentId.Value)
                                group e by s.ParentId!.Value into g
                                select new Count(g.Key, g.Count()))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in bySeason.Concat(byShow))
                unwatched[row.Id] = row.Value;
        }

        foreach (var item in items)
        {
            int? count = kinds.RoleOf(item.Kind)?.IsContainer() == true ? unwatched.GetValueOrDefault(item.Id) : null;
            result[item.Id] = rows.TryGetValue(item.Id, out var s)
                ? new UserStateView(s.Watched, s.PlayCount, s.Favorite, s.Rating, s.LastPlayedAt, s.PositionTicks, count, s.WatchlistAddedAt != null)
                : UserStateView.Empty with { UnwatchedCount = count };
        }
        return result;
    }
}
