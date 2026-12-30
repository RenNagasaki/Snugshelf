using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.Addons;

/// <summary>
/// Runs an action once inside the next write of a service or target: before its transaction starts, after the store has read
/// and checked, or with its context right before the save.
/// </summary>
internal sealed class ServiceWriteRace
{
    private readonly IInterceptor[] _interceptors;
    private Func<Task>? _beforeTransaction;
    private Func<DbContext, Task>? _beforeSave;

    public ServiceWriteRace() => _interceptors = [new Transactions(this), new Saves(this)];

    public void BeforeTransaction(Func<Task> action) => _beforeTransaction = action;

    public void BeforeSave(Func<DbContext, Task> action) => _beforeSave = action;

    public void Use(IServiceCollection services) => services.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(
        sp.GetRequiredService<IDatabaseProvider>(), sp.GetRequiredService<ILoggerFactory>(),
        b => b.AddInterceptors([new ForbiddenSqlGuard(), .. _interceptors]), sp.GetRequiredService<TimeProvider>()));

    private static bool IsServiceWrite(DbContext? db) =>
        db is not null && db.ChangeTracker.Entries().Any(e => e.Entity is ExternalService or ExternalServiceTarget);

    private sealed class Transactions(ServiceWriteRace race) : DbTransactionInterceptor
    {
        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            if (IsServiceWrite(eventData.Context) && Interlocked.Exchange(ref race._beforeTransaction, null) is { } action)
                await action();
            return result;
        }
    }

    private sealed class Saves(ServiceWriteRace race) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsServiceWrite(eventData.Context) && Interlocked.Exchange(ref race._beforeSave, null) is { } action)
                await action(eventData.Context!);
            return result;
        }
    }
}
