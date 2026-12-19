using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Sqlite;

namespace Snugshelf.Data.Sqlite.Tests;

/// <summary>Wartezeit auf die Schreibsperre (B1-c, D68): wirksam ist <c>DefaultTimeout</c>, nicht <c>busy_timeout</c>.</summary>
public sealed class SqliteLockWaitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "snugshelf-sqlite-" + Guid.NewGuid().ToString("N"));

    public SqliteLockWaitTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Lock_wait_is_set_explicitly_in_the_connection_string()
    {
        var provider = new SqliteProvider(Path.Combine(_dir, "snugshelf.db"));

        Assert.Equal(30, SqliteProvider.LockWaitSeconds);
        Assert.Equal(SqliteProvider.LockWaitSeconds, new SqliteConnectionStringBuilder(provider.ConnectionString).DefaultTimeout);
    }

    [Fact]
    public async Task Writer_waits_for_the_lock_wait_beyond_busy_timeout_then_fails_busy()
    {
        // busy_timeout ist 5 s je Versuch, die Wartezeit hier 7 s: Microsoft.Data.Sqlite wiederholt BEGIN IMMEDIATE,
        // bis die Wartezeit um ist, und gibt erst dann SQLITE_BUSY weiter.
        const int lockWait = 7;
        var provider = new SqliteProvider(Path.Combine(_dir, "snugshelf.db"), lockWaitSeconds: lockWait);

        await using var holder = new SqliteConnection(provider.ConnectionString);
        await holder.OpenAsync(Ct);
        await using (var wal = holder.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL";
            await wal.ExecuteNonQueryAsync(Ct);
        }
        await using var held = await holder.BeginTransactionAsync(Ct);

        await using var db = new SnugshelfDbContextFactory(provider).CreateDbContext();
        var watch = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<SqliteException>(() => db.Database.BeginTransactionAsync(Ct));
        watch.Stop();

        Assert.Equal(5, error.SqliteErrorCode); // SQLITE_BUSY
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(lockWait), TimeSpan.FromSeconds(lockWait + 5 + 2));
    }
}
