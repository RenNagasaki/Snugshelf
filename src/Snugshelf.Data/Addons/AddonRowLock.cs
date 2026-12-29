using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Addons;

/// <summary>
/// Serializes transactions that delete the same rows of one addon by different conditions: Postgres locks the rows of a
/// <c>DELETE</c> in the order it finds them, so two such statements can deadlock. A transaction that also writes the addon's
/// store does that before it takes the lock, like an unlink in an addon; everything else it deletes comes after.
/// </summary>
public static class AddonRowLock
{
    /// <summary>
    /// Holds the <c>AddonState</c> row of <paramref name="addonId"/> until the caller's transaction ends; call it before the first
    /// delete outside the addon's store.
    /// </summary>
    /// <exception cref="InvalidOperationException"><paramref name="db"/> has no open transaction.</exception>
    public static async Task TakeAsync(SnugshelfDbContext db, string addonId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The addon row lock needs an open transaction.");
        await db.AddonStates.Where(a => a.AddonId == addonId)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Enabled, a => a.Enabled), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The lock of every addon, one after another in the order in which EF Core updates several of these rows, for a transaction that deletes rows of all of them.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="db"/> has no open transaction.</exception>
    public static async Task TakeAllAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        foreach (var addonId in await db.AddonStates.OrderBy(a => a.Id).Select(a => a.AddonId).ToListAsync(cancellationToken).ConfigureAwait(false))
            await TakeAsync(db, addonId, cancellationToken).ConfigureAwait(false);
    }
}
