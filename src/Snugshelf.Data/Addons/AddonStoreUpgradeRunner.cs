using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Addons;

/// <summary>An addon's store upgrade from one schema version to another, on the runner's context and transaction.</summary>
public delegate Task AddonStoreUpgrade(SnugshelfDbContext db, int fromVersion, int toVersion, CancellationToken cancellationToken);

public enum AddonStoreUpgradeOutcome
{
    /// <summary>Stored and target version are equal, nothing written.</summary>
    Unchanged,

    /// <summary>Stored 0 without an upgrade implementation: only the version was stored.</summary>
    Stored,

    Upgraded,

    /// <summary>The stored data is newer than the addon (ADDONS.md 6.2, as D50): the addon is refused.</summary>
    StoredNewer,

    /// <summary>Stored data of an older schema and no upgrade implementation: the addon is refused.</summary>
    UpgradeMissing,
}

/// <summary>
/// Store schema versions (ADDONS.md 6.2): runs the addon's upgrade and stores the new
/// <c>AddonState.StoreSchemaVersion</c> in one transaction. The only writer of that column.
/// </summary>
public sealed class AddonStoreUpgradeRunner(IDbContextFactory<SnugshelfDbContext> contexts, TimeProvider time)
{
    /// <summary>
    /// <paramref name="stored"/> is the <c>StoreSchemaVersion</c> the caller read; a row that changed meanwhile or is
    /// missing throws. A throwing upgrade rolls back and throws <see cref="AddonFailureException"/>.
    /// </summary>
    public async Task<AddonStoreUpgradeOutcome> RunAsync(string addonId, int stored, int target, AddonStoreUpgrade? upgrade, CancellationToken cancellationToken)
    {
        AddonStoreService.ValidateAddonId(addonId);
        ArgumentOutOfRangeException.ThrowIfNegative(stored);
        ArgumentOutOfRangeException.ThrowIfNegative(target);
        if (stored == target)
            return AddonStoreUpgradeOutcome.Unchanged;
        if (stored > target)
            return AddonStoreUpgradeOutcome.StoredNewer;
        if (upgrade is null && stored > 0)
            return AddonStoreUpgradeOutcome.UpgradeMissing;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (upgrade is not null)
        {
            await AddonFailureException.GuardAsync(addonId, async () =>
            {
                await upgrade(db, stored, target, cancellationToken).ConfigureAwait(false);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var updated = await db.AddonStates.Where(a => a.AddonId == addonId && a.StoreSchemaVersion == stored)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.StoreSchemaVersion, target).SetProperty(a => a.UpdatedAt, now)
                .SetProperty(a => a.Version, a => a.Version + 1), cancellationToken).ConfigureAwait(false);
        if (updated == 0)
            throw new InvalidOperationException($"Addon {addonId} has no state row with store schema version {stored}.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return upgrade is null ? AddonStoreUpgradeOutcome.Stored : AddonStoreUpgradeOutcome.Upgraded;
    }
}
