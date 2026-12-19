using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.History;

/// <summary>
/// Baut den Cache <c>UserItemState.PlayCount</c> und <c>LastPlayedAt</c> aus den <see cref="PlayEvent"/>s und den
/// wirksamen <see cref="ImportRecord"/>s neu auf (D31, M3.5 Welle 0, Review Restplan H-6). Einzige Stelle, die diese
/// beiden Felder schreibt. Rufen Lauf, Neuabgleich, <c>import-purge</c>, <c>rebuild-playcounts</c> und das Zusammenführen.
/// </summary>
public interface IPlayCountRebuilder
{
    /// <summary>
    /// Für <paramref name="itemIds"/> (und nur <paramref name="userIds"/>, wenn gesetzt): <c>PlayCount</c> = Zahl der
    /// gespeicherten Events am Item + Summe der <c>ImportedPlayOffset</c> der wirksamen Records (Quell-Item
    /// <c>Matched</c> auf das Item, ohne <c>MissingSince</c>), <c>LastPlayedAt</c> = Maximum aus letztem Event,
    /// <c>LastResumedAt</c> (D28) und <c>ImportRecord.LastPlayedAt</c> dieser Records. Geparkte Events zählen nie. Fehlt
    /// eine Zeile, obwohl Events oder Records existieren, legt er sie an. Arbeitet im Kontext des Aufrufers und speichert
    /// nicht; Events und Records müssen gespeichert sein (in der offenen Transaktion), Zeilen sieht er auch ungespeichert
    /// (<c>Local</c>).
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
        var items = itemIds.Select(i => (Guid?)i).ToList();
        var users = userIds?.ToList();

        var events = db.PlayEvents.AsNoTracking().Where(e => items.Contains(e.ItemId));
        if (users is not null)
            events = events.Where(e => users.Contains(e.UserId));
        var eventTotals = await events.GroupBy(e => new { e.UserId, e.ItemId })
            .Select(g => new { g.Key.UserId, ItemId = g.Key.ItemId!.Value, Count = g.Count(), Last = g.Max(e => e.PlayedAt) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var records = from r in db.ImportRecords.AsNoTracking()
                      join s in db.ImportSourceItems.AsNoTracking() on r.ImportSourceItemId equals s.Id
                      where items.Contains(s.ItemId) && s.Status == ImportMatchStatus.Matched && s.MissingSince == null
                      select new { r.UserId, s.ItemId, r.ImportedPlayOffset, r.LastPlayedAt };
        if (users is not null)
            records = records.Where(r => users.Contains(r.UserId));
        // Je Gruppe wenige Zeilen (ein Record je Quell-Item und User), deshalb im Speicher summiert: SQLite kann
        // DateTimeOffset nicht aggregieren.
        var recordRows = await records.ToListAsync(cancellationToken).ConfigureAwait(false);

        var totals = new Dictionary<(Guid UserId, Guid ItemId), (int Count, DateTimeOffset? Last)>();
        foreach (var t in eventTotals)
            totals[(t.UserId, t.ItemId)] = (t.Count, t.Last);
        foreach (var r in recordRows)
        {
            var key = (r.UserId, r.ItemId!.Value);
            var (count, last) = totals.GetValueOrDefault(key);
            totals[key] = (count + r.ImportedPlayOffset, Later(last, r.LastPlayedAt));
        }

        var stored = db.UserItemStates.Where(s => itemIds.Contains(s.ItemId));
        if (users is not null)
            stored = stored.Where(s => users.Contains(s.UserId));
        await stored.LoadAsync(cancellationToken).ConfigureAwait(false);
        var states = db.UserItemStates.Local
            .Where(s => itemIds.Contains(s.ItemId) && (users is null || users.Contains(s.UserId)))
            .ToDictionary(s => (s.UserId, s.ItemId));

        foreach (var key in totals.Keys)
        {
            if (!states.ContainsKey(key))
            {
                var state = new UserItemState { UserId = key.UserId, ItemId = key.ItemId };
                db.UserItemStates.Add(state);
                states[key] = state;
            }
        }

        foreach (var (key, state) in states)
        {
            var found = totals.TryGetValue(key, out var total);
            var count = found ? total.Count : 0;
            var last = Later(found ? total.Last : null, state.LastResumedAt);
            if (state.PlayCount != count)
                state.PlayCount = count;
            if (state.LastPlayedAt != last)
                state.LastPlayedAt = last;
        }
    }

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) =>
        (a, b) switch
        {
            ({ } x, { } y) => x >= y ? x : y,
            ({ } x, null) => x,
            (null, var y) => y,
        };
}
