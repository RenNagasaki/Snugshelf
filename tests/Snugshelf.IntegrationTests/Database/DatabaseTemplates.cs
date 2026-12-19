using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Data.Sqlite;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Cli;
using Snugshelf.Server.Database;
using Snugshelf.Server.Startup;

namespace Snugshelf.IntegrationTests.Database;

/// <summary>
/// One template database per provider and test process, in the state <c>snugshelf db upgrade</c> leaves on a fresh
/// database (migrations, meta row, <c>/config/database.lock</c>). <see cref="TestDatabase.CreateAsync"/> copies it.
/// </summary>
public sealed class DatabaseTemplates(PostgresFixture postgres) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<DatabaseKind, DatabaseTemplate> _templates = [];

    /// <summary>Folder of this process's templates (config folders, SQLite file), deleted on dispose.</summary>
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "snugshelf-it", $"templates-{Guid.NewGuid():N}");

    public async Task<DatabaseTemplate> GetAsync(DatabaseKind kind, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_templates.TryGetValue(kind, out var template))
            {
                template = await CreateAsync(kind, cancellationToken);
                _templates[kind] = template;
            }
            return template;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<DatabaseTemplate> CreateAsync(DatabaseKind kind, CancellationToken cancellationToken)
    {
        var startedUtc = DateTime.UtcNow;
        var begin = Stopwatch.GetTimestamp();
        var root = Path.Combine(Root, kind.Name());
        var configDirectory = Path.Combine(root, "config");
        var sqlitePath = Path.Combine(configDirectory, "data", "snugshelf.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sqlitePath)!);
        var connectionString = kind == DatabaseKind.Postgres ? await postgres.CreateTemplateDatabaseAsync(cancellationToken) : null;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Paths:Config"] = configDirectory,
            ["Paths:Cache"] = Path.Combine(root, "cache"),
            ["Paths:Transcode"] = Path.Combine(root, "transcode"),
            ["Database:Provider"] = kind.Name(),
            ["Database:ConnectionString"] = connectionString,
            ["Database:SqlitePath"] = sqlitePath,
        }).Build();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await CliDatabase.RunAsync(configuration, DatabaseStartupMode.Upgrade, takeLock: true, output, error, cancellationToken);
        if (code != ExitCodes.Ok)
            throw new InvalidOperationException($"db upgrade of the {kind.Name()} template failed with exit code {code}: {output}{error}");

        DatabaseTemplate template;
        if (connectionString is not null)
        {
            // CREATE DATABASE ... TEMPLATE refuses while any session is connected to the template.
            PostgresFixture.ClearPools(connectionString);
            template = new DatabaseTemplate(kind, configDirectory, new Npgsql.NpgsqlConnectionStringBuilder(connectionString).Database, null);
        }
        else
        {
            CheckpointAndClose(sqlitePath);
            template = new DatabaseTemplate(kind, configDirectory, null, sqlitePath);
        }
        TestRunTimings.TemplateCreated(startedUtc, kind.Name(), begin);
        return template;
    }

    private static void CheckpointAndClose(string sqlitePath)
    {
        var connectionString = new SqliteProvider(sqlitePath).ConnectionString;
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            checkpoint.ExecuteNonQuery();
            SqliteConnection.ClearPool(connection);
        }

        // A copy of the main file alone would lose every page still in the WAL.
        var wal = sqlitePath + "-wal";
        if (File.Exists(wal) && new FileInfo(wal).Length > 0)
            throw new InvalidOperationException($"The SQLite template still has {new FileInfo(wal).Length} bytes in {wal} after the checkpoint.");
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}

/// <summary>
/// A migrated template: the Postgres database to copy with <c>CREATE DATABASE ... TEMPLATE</c>, or the checkpointed SQLite
/// file, plus the config folder whose <c>database.lock</c> every copy gets.
/// </summary>
public sealed record DatabaseTemplate(DatabaseKind Kind, string ConfigDirectory, string? PostgresDatabase, string? SqlitePath)
{
    /// <summary>Copies the files of the template's state into the config folder of a copy (SQLite file, <c>database.lock</c>).</summary>
    public void CopyFilesTo(string configDirectory, string sqlitePath)
    {
        if (SqlitePath is not null)
            File.Copy(SqlitePath, sqlitePath);
        File.Copy(Path.Combine(ConfigDirectory, ProviderLockFile.FileName), Path.Combine(configDirectory, ProviderLockFile.FileName));
    }
}
