using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;

namespace Snugshelf.Data.Integrations;

/// <summary>How <see cref="ExternalServiceChanges.CommitAsync"/> ended.</summary>
/// <param name="Locked">A participant's lock key was taken; nothing ran and nothing was saved.</param>
/// <param name="RefusedCode">The code a participant refused the change with; nothing was saved.</param>
public sealed record ExternalServiceChangeOutcome(bool Locked, string? RefusedCode)
{
    public static ExternalServiceChangeOutcome Committed { get; } = new(false, null);

    public bool IsCommitted => !Locked && RefusedCode is null;
}

/// <summary>
/// The one change protocol of service rows (D145, decision 1 of plan <c>m8-ext-requests-managers</c>), for the built-in
/// *arr service and for addon services alike. For a change that affects ownership the lock keys of every
/// <see cref="IExternalServiceChangeParticipant"/> are taken in <see cref="JobLockKeys"/> order without waiting before
/// the transaction and held until after the commit; inside the transaction the caller's change runs, then every
/// participant, then the save. Any other change only saves in a transaction.
/// </summary>
public sealed class ExternalServiceChanges(IEnumerable<IExternalServiceChangeParticipant> participants, IJobLock locks, TimeProvider time)
{
    private readonly IReadOnlyList<IExternalServiceChangeParticipant> _participants = [.. participants];

    /// <summary>
    /// Commits <paramref name="change"/>: <paramref name="apply"/> adds, removes or has already modified the tracked rows of
    /// <paramref name="db"/>. A <see cref="Microsoft.EntityFrameworkCore.DbUpdateException"/> of the save reaches the caller.
    /// </summary>
    public async Task<ExternalServiceChangeOutcome> CommitAsync(SnugshelfDbContext db, ExternalServiceChange change, Action<SnugshelfDbContext>? apply,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(change);
        var held = await TakeLocksAsync(change, cancellationToken).ConfigureAwait(false);
        if (held is null)
            return new ExternalServiceChangeOutcome(true, null);
        await using (held)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            apply?.Invoke(db);
            if (change.AffectsOwnership)
            {
                var now = time.GetUtcNow();
                foreach (var participant in _participants)
                {
                    if (await participant.ApplyAsync(db, change, now, cancellationToken).ConfigureAwait(false) is { } code)
                        return new ExternalServiceChangeOutcome(false, code);
                }
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        return ExternalServiceChangeOutcome.Committed;
    }

    /// <summary>Every participant key, sorted, each taken without waiting; <c>null</c> when one is taken (the others are released).</summary>
    private async Task<HeldLocks?> TakeLocksAsync(ExternalServiceChange change, CancellationToken cancellationToken)
    {
        var held = new HeldLocks();
        if (!change.AffectsOwnership)
            return held;
        var keys = _participants.SelectMany(p => p.LockKeys(change)).Distinct(StringComparer.Ordinal).ToList();
        keys.Sort(JobLockKeys.Compare);
        try
        {
            foreach (var key in keys)
            {
                if (await locks.TryAcquireAsync(key, cancellationToken).ConfigureAwait(false) is not { } handle)
                {
                    await held.DisposeAsync().ConfigureAwait(false);
                    return null;
                }
                held.Add(handle);
            }
        }
        catch
        {
            await held.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return held;
    }

    /// <summary>Held lock handles, released in reverse order.</summary>
    private sealed class HeldLocks : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _handles = [];

        public void Add(IAsyncDisposable handle) => _handles.Add(handle);

        public async ValueTask DisposeAsync()
        {
            for (var i = _handles.Count - 1; i >= 0; i--)
                await _handles[i].DisposeAsync().ConfigureAwait(false);
            _handles.Clear();
        }
    }
}

public static class ExternalServiceChangesRegistration
{
    public static IServiceCollection AddExternalServiceChanges(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<ExternalServiceChanges>();
        return services;
    }
}
