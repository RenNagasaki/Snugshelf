using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>Hard deletion (D53, D155): reviews of the batch items go with them, never refuses.</summary>
public sealed class ReviewPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "social";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.ItemIds.Count == 0)
            return counters;
        var ids = batch.ItemIds.ToList();
        var deleted = await db.ItemReviews.Where(r => ids.Contains(r.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
            counters["social.reviews"] = deleted;
        return counters;
    }
}

/// <summary>
/// Merge after D67 (D155): reviews move to the target. When a user reviewed both items, the newer review
/// (<c>UpdatedAt</c>, tie: the target's) stays, the other is dropped first so the unique index (user, item) holds.
/// </summary>
public sealed class ReviewMergeParticipant : IItemMergeParticipant
{
    public string Module => "social";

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
            var rows = await db.ItemReviews.AsNoTracking()
                .Where(r => r.ItemId == pair.FromItemId || r.ItemId == pair.IntoItemId)
                .Select(r => new { r.Id, r.UserId, r.ItemId, r.UpdatedAt })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var losers = rows.GroupBy(r => r.UserId)
                .Where(g => g.Select(r => r.ItemId).Distinct().Count() == 2)
                .Select(g =>
                {
                    var from = g.Single(r => r.ItemId == pair.FromItemId);
                    var into = g.Single(r => r.ItemId == pair.IntoItemId);
                    return from.UpdatedAt > into.UpdatedAt ? into.Id : from.Id;
                })
                .ToList();
            if (losers.Count > 0)
                dropped += await db.ItemReviews.Where(r => losers.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            moved += await db.ItemReviews.Where(r => r.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);
        }
        if (moved > 0)
            counters["social.reviews"] = moved;
        if (dropped > 0)
            counters["social.reviewsDropped"] = dropped;
        return counters;
    }
}
