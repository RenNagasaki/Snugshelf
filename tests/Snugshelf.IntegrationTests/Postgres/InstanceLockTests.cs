using Npgsql;
using Snugshelf.Core.Data;
using Snugshelf.Data.Postgres;

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>Start-Lock bei Postgres (D26): Verbindungsabbruch → sofort neu holen, sonst <see cref="InstanceLockState.Lost"/>.</summary>
public sealed class InstanceLockTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task TerminateLockSessionsAsync(string connectionString)
    {
        await using var admin = new NpgsqlConnection(connectionString);
        await admin.OpenAsync(Ct);
        await using var kill = new NpgsqlCommand(
            "SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = 'snugshelf-instance-lock' AND datname = current_database()",
            admin);
        await kill.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task Lock_is_exclusive_per_database_and_freed_on_dispose()
    {
        var cs = await postgres.CreateDatabaseAsync(Ct);
        var otherDb = await postgres.CreateDatabaseAsync(Ct);
        var first = new PostgresProvider(cs).CreateInstanceLock();
        await using var second = new PostgresProvider(cs).CreateInstanceLock();
        await using var elsewhere = new PostgresProvider(otherDb).CreateInstanceLock();

        Assert.True(await first.TryAcquireAsync(Ct));
        Assert.False(await second.TryAcquireAsync(Ct));
        Assert.True(await elsewhere.TryAcquireAsync(Ct));
        Assert.Equal(InstanceLockState.Held, await first.CheckAsync(Ct));

        await first.DisposeAsync();
        Assert.True(await second.TryAcquireAsync(Ct));
    }

    [Fact]
    public async Task Lost_connection_takes_the_lock_again()
    {
        var cs = await postgres.CreateDatabaseAsync(Ct);
        await using var instanceLock = new PostgresProvider(cs).CreateInstanceLock();
        Assert.True(await instanceLock.TryAcquireAsync(Ct));

        await TerminateLockSessionsAsync(cs);

        Assert.Equal(InstanceLockState.Reacquired, await instanceLock.CheckAsync(Ct));
        Assert.Equal(InstanceLockState.Held, await instanceLock.CheckAsync(Ct));
    }

    [Fact]
    public async Task Lost_connection_with_another_holder_is_lost()
    {
        var cs = await postgres.CreateDatabaseAsync(Ct);
        await using var instanceLock = new PostgresProvider(cs).CreateInstanceLock();
        Assert.True(await instanceLock.TryAcquireAsync(Ct));

        await TerminateLockSessionsAsync(cs);
        // Zwischen Abbruch und Prüfung holt eine zweite Instanz den Lock (z. B. nach einem Postgres-Neustart).
        await using var intruder = new NpgsqlConnection(cs);
        await intruder.OpenAsync(Ct);
        await using (var take = new NpgsqlCommand($"SELECT pg_advisory_lock({PostgresInstanceLock.LockKey})", intruder))
            await take.ExecuteNonQueryAsync(Ct);

        Assert.Equal(InstanceLockState.Lost, await instanceLock.CheckAsync(Ct));
    }
}
