using Npgsql;
using Snugshelf.IntegrationTests.Database;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Snugshelf.IntegrationTests.Postgres.PostgresFixture))]

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>
/// Postgres für die Integrationstests (D58): <c>SNUGSHELF_TEST_PG</c> (CI-Service oder lokale Instanz),
/// sonst Testcontainers <c>postgres:18</c>. Je Testlauf eine frische Datenbank, danach gelöscht, dazu je Test auf
/// Wunsch weitere über <see cref="CreateDatabaseAsync"/> (Startschritte brauchen eine leere DB).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "SNUGSHELF_TEST_PG";
    public const string ContainerImage = "postgres:18";

    private PostgreSqlContainer? _container;
    private string? _adminConnectionString;
    private string? _databaseName;
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _extraDatabases = [];

    /// <summary>Connection-String auf die frische Test-Datenbank.</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>"env" oder "testcontainers", für Meldungen.</summary>
    public string Source { get; private set; } = string.Empty;

    /// <summary>The per-process template databases both providers copy from (<see cref="TestDatabase.CreateAsync"/>).</summary>
    public DatabaseTemplates Templates { get; }

    public PostgresFixture() => Templates = new DatabaseTemplates(this);

    public async ValueTask InitializeAsync()
    {
        var fromEnv = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            Source = "env";
            _adminConnectionString = fromEnv;
        }
        else
        {
            Source = "testcontainers";
            // Der volle Lauf braucht höchstens rund 40 Verbindungen und ist auch mit dem Standard von 100 grün
            // (der CI-Postgres bleibt bewusst bei 100, damit offen gelassene Verbindungen auffallen). Lokal 500
            // als Reserve. Ergänzt die Standard-Befehle von Testcontainers (fsync=off usw.).
            _container = new PostgreSqlBuilder(ContainerImage).WithCommand("-c", "max_connections=500").Build();
            await _container.StartAsync();
            _adminConnectionString = _container.GetConnectionString();
        }

        _databaseName = NewName();
        ConnectionString = await CreateAsync(_databaseName, CancellationToken.None);
    }

    /// <summary>Eine weitere, leere Datenbank, am Ende des Laufs gelöscht.</summary>
    public async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken = default)
    {
        var name = NewName();
        _extraDatabases.Add(name);
        return await CreateAsync(name, cancellationToken);
    }

    /// <summary>An empty database for <see cref="DatabaseTemplates"/>, dropped at the end of the run.</summary>
    public async Task<string> CreateTemplateDatabaseAsync(CancellationToken cancellationToken = default)
    {
        var name = $"snugshelf_template_{Guid.CreateVersion7():N}";
        _extraDatabases.Add(name);
        return await CreateAsync(name, cancellationToken);
    }

    /// <summary>A copy of <paramref name="template"/>, dropped at the end of the run. Nobody may be connected to the template.</summary>
    public async Task<string> CreateFromTemplateAsync(string template, CancellationToken cancellationToken = default)
    {
        var name = NewName();
        _extraDatabases.Add(name);
        return await CreateAsync(name, cancellationToken, template);
    }

    private static string NewName() => $"snugshelf_test_{Guid.CreateVersion7():N}";

    private async Task<string> CreateAsync(string name, CancellationToken cancellationToken, string? template = null)
    {
        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync(cancellationToken);
            var sql = template is null ? $"CREATE DATABASE \"{name}\"" : $"CREATE DATABASE \"{name}\" TEMPLATE \"{template}\"";
            await using var create = new NpgsqlCommand(sql, admin);
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = name }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        await Templates.DisposeAsync();
        if (_adminConnectionString is not null && _databaseName is not null && _container is null)
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            foreach (var name in _extraDatabases.Append(_databaseName))
            {
                await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", admin);
                await drop.ExecuteNonQueryAsync();
            }
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>
    /// Leert die Npgsql-Pools zu <paramref name="connectionString"/>: den direkten und den des EF-Kontexts
    /// (<see cref="Snugshelf.Data.Postgres.PostgresProvider.WithoutJit"/>, eine andere Zeichenkette, also ein eigener Pool).
    /// </summary>
    public static void ClearPools(string connectionString)
    {
        foreach (var pooled in new[] { connectionString, Snugshelf.Data.Postgres.PostgresProvider.WithoutJit(connectionString) })
        {
            using var connection = new NpgsqlConnection(pooled);
            NpgsqlConnection.ClearPool(connection);
        }
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
