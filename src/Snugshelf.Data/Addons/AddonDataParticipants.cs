using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Addons;

/// <summary>
/// Hard deletion (ADDONS.md 6.2, D160): <c>item</c> and <c>user-item</c> rows of the batch items go in every batch, the
/// <c>library</c> rows in the final batch of a library deletion. Then every addon's purge callback runs in the batch's
/// transaction. Never refuses.
/// </summary>
public sealed class AddonDataPurgeParticipant(IAddonLifecycleCallbacks callbacks) : IItemPurgeParticipant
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
        foreach (var callback in callbacks.Callbacks)
            await AddonFailureException.GuardAsync(callback.AddonId, () => callback.OnItemsPurgedAsync(db, batch, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        return counters;
    }
}

/// <summary>
/// Merge after D67 (ADDONS.md 6.2): a source row whose addon, scope, user and key also exist at the target is decided by
/// the addon's rule for that key (<c>keep-target</c> by default, <c>keep-newer</c>, <c>custom</c>); every other source
/// row moves to the target. Then every addon's merge callback runs in the merge transaction.
/// </summary>
public sealed class AddonDataMergeParticipant(IAddonMergePolicies policies, IAddonLifecycleCallbacks callbacks, TimeProvider time) : IItemMergeParticipant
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
        long moved = 0, dropped = 0, merged = 0;
        foreach (var pair in merge.Pairs)
        {
            Guid? from = pair.FromItemId, into = pair.IntoItemId;
            var rows = await db.AddonData.AsNoTracking()
                .Where(d => d.ItemId == from || d.ItemId == into)
                .Select(d => new MergeRow(d.Id, d.AddonId, d.Scope, d.UserId, d.Key, d.ItemId == into, d.UpdatedAt))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var atTarget = rows.Where(r => r.AtTarget).ToDictionary(r => (r.AddonId, r.Scope, r.UserId, r.Key));
            var delete = new List<Guid>();
            foreach (var source in rows.Where(r => !r.AtTarget))
            {
                if (!atTarget.TryGetValue((source.AddonId, source.Scope, source.UserId, source.Key), out var target))
                    continue;
                var rule = policies.Resolve(source.AddonId, source.Key);
                switch (rule.Policy)
                {
                    case AddonMergePolicy.KeepNewer when source.UpdatedAt > target.UpdatedAt:
                        delete.Add(target.Id);
                        break;
                    case AddonMergePolicy.Custom:
                        await MergeCustomAsync(db, rule.Custom!, source, target, pair, cancellationToken).ConfigureAwait(false);
                        delete.Add(source.Id);
                        merged++;
                        break;
                    default:
                        delete.Add(source.Id);
                        break;
                }
            }
            if (delete.Count > 0)
                dropped += await db.AddonData.Where(d => delete.Contains(d.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            moved += await db.AddonData.Where(d => d.ItemId == from)
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.ItemId, into), cancellationToken).ConfigureAwait(false);
        }
        foreach (var callback in callbacks.Callbacks)
            await AddonFailureException.GuardAsync(callback.AddonId, () => callback.OnItemsMergedAsync(db, merge, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        if (moved > 0)
            counters["addons.storeRows"] = moved;
        if (dropped > 0)
            counters["addons.storeRowsDropped"] = dropped;
        if (merged > 0)
            counters["addons.storeRowsMerged"] = merged;
        return counters;
    }

    private async Task MergeCustomAsync(SnugshelfDbContext db, AddonCustomMerge custom, MergeRow source, MergeRow target, ItemMergePair pair,
        CancellationToken cancellationToken)
    {
        var values = await db.AddonData.AsNoTracking().Where(d => d.Id == source.Id || d.Id == target.Id)
            .Select(d => new { d.Id, Entry = new AddonStoreEntry(d.Key, d.Value, d.Version, d.UpdatedAt) })
            .ToDictionaryAsync(d => d.Id, d => d.Entry, cancellationToken).ConfigureAwait(false);
        var conflict = new AddonMergeConflict(source.AddonId, source.Scope, source.Key, source.UserId, pair.FromItemId, pair.IntoItemId,
            values[source.Id], values[target.Id]);
        var value = await AddonFailureException.GuardAsync(source.AddonId, async () =>
        {
            var result = await custom(db, conflict, cancellationToken).ConfigureAwait(false);
            AddonStoreService.ValidateJson(result);
            if (System.Text.Encoding.UTF8.GetByteCount(result) > AddonStoreService.MaxValueBytes)
                throw new InvalidOperationException($"The merged value of '{source.Key}' is larger than {AddonStoreService.MaxValueBytes} bytes.");
            return result;
        }, cancellationToken).ConfigureAwait(false);
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        await db.AddonData.Where(d => d.Id == target.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, value).SetProperty(d => d.UpdatedAt, now).SetProperty(d => d.Version, d => d.Version + 1),
                cancellationToken).ConfigureAwait(false);
    }

    private sealed record MergeRow(Guid Id, string AddonId, AddonDataScope Scope, Guid? UserId, string Key, bool AtTarget, DateTimeOffset UpdatedAt);
}

/// <summary>
/// Deletion table (ARCHITECTURE section 7, D160): the user's <c>user</c> and <c>user-item</c> store rows go with the
/// user; <c>AddonState.InstalledByUserId</c>, <c>AddonRepository.CreatedByUserId</c> and
/// <c>AddonPublisherKey.TrustedByUserId</c> are nulled, the addon, repository and key stay. Runs before
/// <see cref="Users.SocialUserDeletionStep"/>, whose deletes need the <see cref="AddonRowLock"/> taken here.
/// </summary>
internal sealed class AddonUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["AddonData", "AddonState", "AddonRepository", "AddonPublisherKey"];

    public int Order => 39;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        Guid? userId = context.UserId;
        await db.AddonData.Where(d => d.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await AddonRowLock.TakeAllAsync(db, cancellationToken).ConfigureAwait(false);
        await db.AddonStates.Where(a => a.InstalledByUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.InstalledByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        await db.AddonRepositories.Where(r => r.CreatedByUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.CreatedByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
        await db.AddonPublisherKeys.Where(k => k.TrustedByUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.TrustedByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Every addon's callback before the deletion, as the first step of all: stored data and secrets of the user are still
/// readable. Registered through DI like <see cref="AddonCallbackUserDeletionStep"/>.
/// </summary>
public sealed class AddonUserDeletingStep(IAddonLifecycleCallbacks callbacks) : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = [];

    public int Order => 0;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var callback in callbacks.Callbacks)
            await callback.OnUserDeletingAsync(db, context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Every addon's user deletion callback, after <see cref="AddonUserDeletionStep"/> removed the user's store rows and in
/// the deletion's transaction. Registered through DI because <c>CoreUserDeletionSteps</c> are built without it.
/// </summary>
public sealed class AddonCallbackUserDeletionStep(IAddonLifecycleCallbacks callbacks) : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = [];

    public int Order => 41;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        foreach (var callback in callbacks.Callbacks)
            await AddonFailureException.GuardAsync(callback.AddonId, () => callback.OnUserDeletedAsync(db, context.UserId, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
    }
}
