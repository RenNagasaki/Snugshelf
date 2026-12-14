using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Addons;

/// <summary>
/// Hard deletion (ADDONS.md 6.2, D160): <c>item</c> and <c>user-item</c> rows of the batch items go in every batch, the
/// <c>library</c> rows in the final batch of a library deletion. Never refuses.
/// </summary>
public sealed class AddonDataPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "addons";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        long deleted = 0;
        if (batch.ItemIds.Count > 0)
        {
            var ids = batch.ItemIds.Select(i => (Guid?)i).ToList();
            deleted += await db.AddonData.Where(d => ids.Contains(d.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (batch.Reason == PurgeReason.LibraryDelete && batch.IsFinal)
        {
            Guid? libraryId = batch.LibraryId;
            deleted += await db.AddonData.Where(d => d.LibraryId == libraryId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
        if (deleted > 0)
            counters["addons.storeRows"] = deleted;
        return counters;
    }
}

/// <summary>
/// Merge after D67 with the default policy <c>keep-target</c> (ADDONS.md 6.2): a source row whose addon, scope, user and
/// key already exist at the target is dropped, every other source row moves to the target.
/// </summary>
public sealed class AddonDataMergeParticipant : IItemMergeParticipant
{
    public string Module => "addons";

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
            Guid? from = pair.FromItemId, into = pair.IntoItemId;
            var rows = await db.AddonData.AsNoTracking()
                .Where(d => d.ItemId == from || d.ItemId == into)
                .Select(d => new { d.Id, d.AddonId, d.Scope, d.UserId, d.Key, d.ItemId })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var atTarget = rows.Where(r => r.ItemId == into).Select(r => (r.AddonId, r.Scope, r.UserId, r.Key)).ToHashSet();
            var losers = rows.Where(r => r.ItemId == from && atTarget.Contains((r.AddonId, r.Scope, r.UserId, r.Key)))
                .Select(r => r.Id)
                .ToList();
            if (losers.Count > 0)
                dropped += await db.AddonData.Where(d => losers.Contains(d.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            moved += await db.AddonData.Where(d => d.ItemId == from)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.ItemId, into), cancellationToken).ConfigureAwait(false);
        }
        if (moved > 0)
            counters["addons.storeRows"] = moved;
        if (dropped > 0)
            counters["addons.storeRowsDropped"] = dropped;
        return counters;
    }
}

/// <summary>
/// Deletion table (ARCHITECTURE section 7, D160): the user's <c>user</c> and <c>user-item</c> store rows go with the
/// user; <c>AddonState.InstalledByUserId</c> is nulled, the addon stays.
/// </summary>
internal sealed class AddonUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["AddonData", "AddonState"];

    public int Order => 40;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        Guid? userId = context.UserId;
        await db.AddonData.Where(d => d.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.AddonStates.Where(a => a.InstalledByUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.InstalledByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
    }
}
