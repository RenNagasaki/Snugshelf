using Microsoft.EntityFrameworkCore;
using Npgsql;
using Snugshelf.Data;
using Snugshelf.Data.Postgres;

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>Der EF-Kontext läuft ohne JIT (<see cref="PostgresProvider.WithoutJit"/>), eigene <c>Options</c> des Betreibers gewinnen.</summary>
public sealed class JitSettingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> ShowAsync(SnugshelfDbContext db, string setting)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SHOW {setting}";
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task Context_connections_run_without_jit()
    {
        var provider = new PostgresProvider(postgres.ConnectionString);
        await using var db = new SnugshelfDbContextFactory(provider).CreateDbContext();

        Assert.Equal("off", await ShowAsync(db, "jit"));
        PostgresFixture.ClearPools(postgres.ConnectionString);
    }

    [Fact]
    public async Task Operator_options_keep_their_values_and_win_over_the_default()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Options = "-c jit=on -c statement_timeout=5000" }.ConnectionString;
        await using var db = new SnugshelfDbContextFactory(new PostgresProvider(connectionString)).CreateDbContext();

        Assert.Equal("on", await ShowAsync(db, "jit"));
        Assert.Equal("5s", await ShowAsync(db, "statement_timeout"));
        PostgresFixture.ClearPools(connectionString);
    }
}
