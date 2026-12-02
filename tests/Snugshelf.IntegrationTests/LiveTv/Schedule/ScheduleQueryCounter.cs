using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>Counts reader commands while <see cref="Counting"/> is set; shared by the Live TV schedule tests.</summary>
public sealed class ScheduleQueryCounter : DbCommandInterceptor
{
    private int _count;

    public volatile bool Counting;

    public int Count => Volatile.Read(ref _count);

    /// <summary>A context factory on <paramref name="database"/> with the usual guard plus this counter.</summary>
    public SnugshelfDbContextFactory Contexts(TestDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        return new(database.CreateProvider(), configure: b => b.AddInterceptors(new ForbiddenSqlGuard(), this));
    }

    /// <summary>Runs <paramref name="action"/> and returns the number of queries it sent.</summary>
    public async Task<int> CountAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Interlocked.Exchange(ref _count, 0);
        Counting = true;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            Counting = false;
        }
        return Count;
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        if (Counting)
            Interlocked.Increment(ref _count);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (Counting)
            Interlocked.Increment(ref _count);
        return ValueTask.FromResult(result);
    }
}
