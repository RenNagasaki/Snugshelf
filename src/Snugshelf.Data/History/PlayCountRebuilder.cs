using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.History;

/// <summary>
/// Baut den Cache <c>UserItemState.PlayCount</c> und <c>LastPlayedAt</c> aus den <see cref="PlayEvent"/>s neu auf (D31).
/// Einzige Stelle, die diese beiden Felder schreibt. Fassung M2: ohne Import-Offsets (<c>ImportedPlayOffset</c>), M3.5
/// ersetzt die Umsetzung (Review Restplan H-5).
/// </summary>
public interface IPlayCountRebuilder
{
    /// <summary>
    /// Für <paramref name="itemIds"/> (und nur <paramref name="userIds"/>, wenn gesetzt): <c>PlayCount</c> = Zahl der
    /// gespeicherten Events, <c>LastPlayedAt</c> = Maximum aus letztem Event und <c>LastResumedAt</c> (D28). Fehlt eine
    /// Zeile, obwohl Events existieren, legt er sie an. Arbeitet im Kontext des Aufrufers und speichert nicht; Events
    /// müssen gespeichert sein (in der offenen Transaktion), Zeilen sieht er auch ungespeichert (<c>Local</c>).
    /// </summary>
    Task RebuildAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid>? userIds, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}

public sealed class PlayCountRebuilder : IPlayCountRebuilder
{
    public async Task RebuildAsync(SnugshelfDbContext db, IReadOnlyCollection<Guid>? userIds, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(itemIds);
        if (itemIds.Count == 0)
            return;
        var items = itemIds.ToList();
        var users = userIds?.ToList();

        var events = db.PlayEvents.AsNoTracking().Where(e => items.Contains(e.ItemId));
        if (users is not null)
            events = events.Where(e => users.Contains(e.UserId));
        var totals = await events.GroupBy(e => new { e.UserId, e.ItemId })
            .Select(g => new { g.Key.UserId, g.Key.ItemId, Count = g.Count(), Last = g.Max(e => e.PlayedAt) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var stored = db.UserItemStates.Where(s => items.Contains(s.ItemId));
        if (users is not null)
            stored = stored.Where(s => users.Contains(s.UserId));
        await stored.LoadAsync(cancellationToken).ConfigureAwait(false);
        var states = db.UserItemStates.Local
            .Where(s => items.Contains(s.ItemId) && (users is null || users.Contains(s.UserId)))
            .ToDictionary(s => (s.UserId, s.ItemId));

        foreach (var total in totals)
        {
            if (!states.ContainsKey((total.UserId, total.ItemId)))
            {
                var state = new UserItemState { UserId = total.UserId, ItemId = total.ItemId };
                db.UserItemStates.Add(state);
                states[(total.UserId, total.ItemId)] = state;
            }
        }

        var byKey = totals.ToDictionary(t => (t.UserId, t.ItemId));
        foreach (var (key, state) in states)
        {
            var found = byKey.TryGetValue(key, out var total);
            var count = found ? total!.Count : 0;
            DateTimeOffset? last = found ? total!.Last : null;
            if (state.LastResumedAt is { } resumed && (last is null || resumed > last))
                last = resumed;
            if (state.PlayCount != count)
                state.PlayCount = count;
            if (state.LastPlayedAt != last)
                state.LastPlayedAt = last;
        }
    }
}
