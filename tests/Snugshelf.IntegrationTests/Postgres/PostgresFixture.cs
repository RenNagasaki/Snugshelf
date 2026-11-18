using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Snugshelf.IntegrationTests.Postgres.PostgresFixture))]

namespace Snugshelf.IntegrationTests.Postgres;

/// <summary>
/// Postgres für die Integrationstests (D58): <c>SNUGSHELF_TEST_PG</c> (CI-Service oder lokale Instanz),
/// sonst Testcontainers <c>postgres:18</c>. Je Testlauf eine frische Datenbank, danach gelöscht.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string EnvironmentVariable = "SNUGSHELF_TEST_PG";
    public const string ContainerImage = "postgres:18";

    private PostgreSqlContainer? _container;
    private string? _adminConnectionString;
    private string? _databaseName;

    /// <summary>Connection-String auf die frische Test-Datenbank.</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    /// <summary>"env" oder "testcontainers", für Meldungen.</summary>
    public string Source { get; private set; } = string.Empty;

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
            _container = new PostgreSqlBuilder(ContainerImage).Build();
            await _container.StartAsync();
            _adminConnectionString = _container.GetConnectionString();
        }

        _databaseName = $"snugshelf_test_{Guid.CreateVersion7():N}";
        await using (var admin = new NpgsqlConnection(_adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString) { Database = _databaseName }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_adminConnectionString is not null && _databaseName is not null && _container is null)
        {
            NpgsqlConnection.ClearAllPools();
            await using var admin = new NpgsqlConnection(_adminConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
