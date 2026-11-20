using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Postgres;
using Snugshelf.Data.Sqlite;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>Beide Provider als Theorie-Daten: Jeder DB-Integrationstest läuft gegen Postgres und SQLite (DATABASE.md „Tests“).</summary>
public sealed class AllDatabaseKinds : TheoryData<DatabaseKind>
{
    public AllDatabaseKinds()
    {
        Add(DatabaseKind.Postgres);
        Add(DatabaseKind.Sqlite);
    }
}

/// <summary>
/// Eine frische, leere Datenbank eines Providers mit eigenem Ordner (<c>/config</c>, SQLite-Datei). Liefert die
/// Einstellungen für den Host, einen Provider und Kontexte mit <see cref="ForbiddenSqlGuard"/>.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    private TestDatabase(DatabaseKind kind, string root, string? connectionString)
    {
        Kind = kind;
        Root = root;
        ConnectionString = connectionString;
    }

    public DatabaseKind Kind { get; }

    /// <summary>Ordner für <c>Paths:*</c>, geteilt von allen Instanzen auf dieser DB.</summary>
    public string Root { get; }

    public string? ConnectionString { get; }

    public string SqlitePath => Path.Combine(Root, "config", "data", "snugshelf.db");

    public static async Task<TestDatabase> CreateAsync(DatabaseKind kind, PostgresFixture postgres, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(postgres);
        var root = Path.Combine(Path.GetTempPath(), "snugshelf-it", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config", "data"));
        var connectionString = kind == DatabaseKind.Postgres ? await postgres.CreateDatabaseAsync(cancellationToken) : null;
        return new TestDatabase(kind, root, connectionString);
    }

    public Dictionary<string, string?> Settings(params (string Key, string? Value)[] extra)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Database:Provider"] = Kind.Name(),
            ["Database:ConnectionString"] = ConnectionString,
            ["Database:SqlitePath"] = SqlitePath,
        };
        foreach (var (key, value) in extra)
            settings[key] = value;
        return settings;
    }

    /// <summary>Ein Host auf dieser DB mit den Startschritten. Mehrere Hosts teilen Ordner und DB (zweite Instanz).</summary>
    public Task<TestHost> StartHostAsync(CancellationToken cancellationToken, params (string Key, string? Value)[] extra) =>
        TestHost.StartAsync(Root, Settings(extra), cancellationToken);

    /// <summary>Wie <see cref="StartHostAsync"/>, mit eigenen Diensten (Fake-Clock, Test-Hooks).</summary>
    public Task<TestHost> StartHostAsync(Action<IServiceCollection> configureServices, CancellationToken cancellationToken, params (string Key, string? Value)[] extra) =>
        TestHost.StartAsync(Root, Settings(extra), cancellationToken, configureServices);

    /// <summary>Wie <see cref="StartHostAsync"/>, mit Test-Anmeldung (<c>TestAuthHandler</c>).</summary>
    public Task<TestHost> StartHostWithTestAuthAsync(CancellationToken cancellationToken) =>
        TestHost.StartAsync(Root, Settings(), cancellationToken, s => s.AddTestAuth());

    public IDatabaseProvider CreateProvider() => Kind == DatabaseKind.Postgres
        ? new PostgresProvider(ConnectionString!)
        : new SqliteProvider(SqlitePath);

    public SnugshelfDbContextFactory CreateContexts() =>
        new(CreateProvider(), configure: b => b.AddInterceptors(new ForbiddenSqlGuard()));

    /// <summary>
    /// Leert den Pool der eigenen DB (sonst bleiben Leerlauf-Verbindungen bis zu 5 min offen). Bei Postgres reicht der
    /// Pool zu <see cref="ConnectionString"/>: Der Host nutzt genau diese Zeichenkette, seine übrigen Verbindungen sind
    /// ungepoolt (<c>PostgresProvider.Unpooled</c>). Vorher den Host entsorgen, offene Verbindungen schließen erst bei Rückgabe.
    /// </summary>
    public void Dispose()
    {
        if (ConnectionString is not null)
        {
            using var connection = new Npgsql.NpgsqlConnection(ConnectionString);
            Npgsql.NpgsqlConnection.ClearPool(connection);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(Root))
            Directory.Delete(Root, recursive: true);
    }
}
