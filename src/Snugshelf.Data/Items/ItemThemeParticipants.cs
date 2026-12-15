using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Items;

namespace Snugshelf.Data.Items;

/// <summary>Hard deletion (D53, D162): the theme rows of the batch items go with them, never refuses. Files stay for housekeeping.</summary>
public sealed class ItemThemePurgeParticipant : IItemPurgeParticipant
{
    public string Module => "metadata";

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
        var deleted = await db.ItemThemes.Where(t => ids.Contains(t.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
            counters["metadata.themes"] = deleted;
        return counters;
    }
}

/// <summary>
/// Merge after D67 (D162): the source's theme rows are dropped, the target keeps its own; the target's next refresh decides
/// the themes anew from its folders and sources (D125).
/// </summary>
public sealed class ItemThemeMergeParticipant : IItemMergeParticipant
{
    public string Module => "metadata";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        var sources = merge.Pairs.Select(p => p.FromItemId).ToList();
        if (sources.Count == 0)
            return counters;
        var dropped = await db.ItemThemes.Where(t => sources.Contains(t.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (dropped > 0)
            counters["metadata.themesDropped"] = dropped;
        return counters;
    }
}
