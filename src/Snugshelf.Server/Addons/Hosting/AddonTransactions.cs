using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IAddonTransactions"/> of one addon (contract 1.8.0). <see cref="Bind"/> and <see cref="RunBoundAsync"/> also
/// serve the core operations that hand bound services to an addon (housekeeping, user deletion).
/// </summary>
public sealed class AddonTransactions(
    AddonContext context,
    IDbContextFactory<SnugshelfDbContext> contexts,
    TimeProvider time,
    AddonStore store,
    AddonSecrets secrets,
    AddonAudit audit,
    AddonFeedStates feedStates,
    AddonNotifications notifications) : IAddonTransactions
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(IAddonTransactions.MaxSeconds);

    private const string CommitCheck = "addon_commit";

    public async Task<bool> RunAsync(Func<AddonTransaction, CancellationToken, Task<bool>> callback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        AddonTransactionScope.ThrowIfActive();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await RunBoundAsync(db, callback, cancellationToken).ConfigureAwait(false))
            return false;
        // Postgres turns the commit of an aborted transaction into a silent rollback; a savepoint fails there instead.
        await transaction.CreateSavepointAsync(CommitCheck, CancellationToken.None).ConfigureAwait(false);
        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Runs addon code with the services of <see cref="Bind"/> on <paramref name="db"/> and its open transaction, inside
    /// <see cref="AddonTransactionScope"/> and at most <see cref="Limit"/>. When the call returns or throws, the bound services
    /// are closed and no database call of the callback runs any more, so the caller may commit or roll back (also to a
    /// savepoint). A callback that ignores its token runs on without the caller and keeps being refused.
    /// </summary>
    /// <exception cref="TimeoutException">The callback took longer than <see cref="Limit"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async Task<T> RunBoundAsync<T>(SnugshelfDbContext db, Func<AddonTransaction, CancellationToken, Task<T>> callback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(callback);
        cancellationToken.ThrowIfCancellationRequested();
        var gate = new AddonBoundGate();
        var bound = Bind(db, gate);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stopping = Task.CompletedTask;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var limit = Task.Delay(Limit, time, waiting.Token);
        // On the pool, so a callback that blocks before its first await cannot hold the caller either.
        var running = Task.Run(() => InScopeAsync(callback, bound, stop.Token), CancellationToken.None);
        try
        {
            if (await Task.WhenAny(running, limit).ConfigureAwait(false) != running)
            {
                if (limit.IsCanceled)
                    throw new OperationCanceledException(cancellationToken);
                throw new TimeoutException($"A transaction callback of addon {context.Id} took longer than {IAddonTransactions.MaxSeconds} seconds.");
            }
            var result = await running.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch
        {
            stopping = stop.CancelAsync();
            throw;
        }
        finally
        {
            await waiting.CancelAsync().ConfigureAwait(false);
            await gate.CloseAsync().ConfigureAwait(false);
            _ = EndAsync(running, stopping, stop);
        }
    }

    /// <summary>The addon's services on <paramref name="db"/> and its open transaction, until <paramref name="gate"/> closes.</summary>
    public AddonTransaction Bind(SnugshelfDbContext db, AddonBoundGate gate) =>
        new(store.Bind(db, gate), secrets.Bind(db, gate), audit.Bind(db, gate), feedStates.Bind(db, gate), notifications.Bind(db, gate));

    private static async Task<T> InScopeAsync<T>(Func<AddonTransaction, CancellationToken, Task<T>> callback, AddonTransaction bound, CancellationToken cancellationToken)
    {
        using var scope = AddonTransactionScope.Enter();
        return await callback(bound, cancellationToken).ConfigureAwait(false);
    }

    // Waits for a callback that ran on, so its late exception is observed and its token source lives as long as it does.
    private static async Task EndAsync(Task running, Task stopping, CancellationTokenSource stop)
    {
        await Task.WhenAll(running, stopping).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
