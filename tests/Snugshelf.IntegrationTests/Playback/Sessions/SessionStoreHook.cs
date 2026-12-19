using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.Playback.Sessions;

/// <summary>
/// Test hook of <c>PlaybackSessionStore</c> (M6 wave 0d, D-4), registered in the test host only: forced insert failures
/// of a <see cref="PlaybackSession"/> and a rendezvous inside the next save that adds or changes one.
/// </summary>
internal sealed class SessionStoreHook : SaveChangesInterceptor
{
    private int _failures;
    private Func<Task>? _rendezvous;

    /// <summary>How many of the coming inserts fail with <see cref="DbUpdateException"/> (an index violation for the store).</summary>
    public int Failures
    {
        get => Volatile.Read(ref _failures);
        set => Volatile.Write(ref _failures, value);
    }

    /// <summary>Runs once inside the next save of a session, before it reaches the database.</summary>
    public Func<Task>? Rendezvous { set => Volatile.Write(ref _rendezvous, value); }

    public void Use(IServiceCollection services) =>
        services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
            sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(new ForbiddenSqlGuard(), this)));

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        var sessions = eventData.Context!.ChangeTracker.Entries<PlaybackSession>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified).ToList();
        if (sessions.Count == 0)
            return result;
        if (Interlocked.Exchange(ref _rendezvous, null) is { } rendezvous)
            await rendezvous();
        if (sessions.Any(e => e.State == EntityState.Added) && TakeFailure())
            throw new DbUpdateException("Test: the insert of the session fails.");
        return result;
    }

    private bool TakeFailure()
    {
        while (true)
        {
            var left = Volatile.Read(ref _failures);
            if (left <= 0)
                return false;
            if (Interlocked.CompareExchange(ref _failures, left - 1, left) == left)
                return true;
        }
    }
}
