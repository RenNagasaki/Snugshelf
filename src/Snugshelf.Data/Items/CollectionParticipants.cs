using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>
/// Merge after D67 (D155): collection memberships move to the target, so manual memberships survive. When the target is
/// already a member of the same collection, the source row is dropped and the target keeps the lower position.
/// Hard deletion needs no participant: <c>ItemCollection</c> goes by cascade.
/// </summary>
public sealed class CollectionMergeParticipant : IItemMergeParticipant
{
    public string Module => "collections";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long moved = 0, dropped = 0;
        foreach (var pair in merge.Pairs)
        {
            var from = await db.ItemCollections.AsNoTracking().Where(c => c.ItemId == pair.FromItemId)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (from.Count == 0)
                continue;
            var into = await db.ItemCollections.AsNoTracking().Where(c => c.ItemId == pair.IntoItemId)
                .ToDictionaryAsync(c => c.CollectionId, cancellationToken).ConfigureAwait(false);
            foreach (var row in from)
            {
                if (into.TryGetValue(row.CollectionId, out var existing))
                {
                    if (row.Position is { } position && (existing.Position is null || position < existing.Position))
                    {
                        await db.ItemCollections.Where(c => c.ItemId == pair.IntoItemId && c.CollectionId == row.CollectionId)
                            .ExecuteUpdateAsync(u => u.SetProperty(c => c.Position, position), cancellationToken).ConfigureAwait(false);
                    }
                    dropped++;
                }
                else
                {
                    // The key holds the item id, so the row is re-created on the target instead of updated in place.
                    db.ItemCollections.Add(new ItemCollection
                    {
                        ItemId = pair.IntoItemId,
                        CollectionId = row.CollectionId,
                        Position = row.Position,
                        AddedByUserId = row.AddedByUserId,
                    });
                    moved++;
                }
            }
            await db.ItemCollections.Where(c => c.ItemId == pair.FromItemId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (moved > 0)
            counters["collections.memberships"] = moved;
        if (dropped > 0)
            counters["collections.duplicatesDropped"] = dropped;
        return counters;
    }
}
