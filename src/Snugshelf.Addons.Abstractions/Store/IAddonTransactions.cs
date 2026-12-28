using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>Several writes of the addon in one database transaction (contract 1.8.0, host service).</summary>
public interface IAddonTransactions
{
    /// <summary>The time a callback has, in seconds.</summary>
    public const int MaxSeconds = 10;

    /// <summary>
    /// Opens a transaction and runs <paramref name="callback"/> with services bound to it. <c>true</c> commits; <c>false</c>,
    /// an exception or <see cref="MaxSeconds"/> seconds roll everything back. Returns what the callback returned; its
    /// exception is passed on.
    /// <para>Inside the callback write only through the <see cref="AddonTransaction"/>: every other host service of the addon
    /// that writes to the database (store, secrets, audit, feed entry states, notifications, jobs, notices, services, a
    /// nested transaction) throws <see cref="InvalidOperationException"/>. The bound services close when the callback ends
    /// or runs out of time; a later call throws <see cref="InvalidOperationException"/>. Keep network calls outside, the
    /// transaction blocks other writers.</para>
    /// </summary>
    /// <exception cref="TimeoutException">The callback took longer than <see cref="MaxSeconds"/> seconds; nothing is stored.</exception>
    /// <exception cref="InvalidOperationException">The call comes from inside another transaction callback.</exception>
    Task<bool> RunAsync(Func<AddonTransaction, CancellationToken, Task<bool>> callback, CancellationToken cancellationToken = default);
}

/// <summary>The services bound to one transaction of <see cref="IAddonTransactions"/> (contract 1.8.0); valid only inside its callback.</summary>
public sealed record AddonTransaction(
    IAddonStore Store,
    IAddonSecrets Secrets,
    IAddonAudit Audit,
    IAddonFeedStates FeedStates,
    IAddonNotifications Notifications);
