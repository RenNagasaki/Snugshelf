using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Snugshelf.Core.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Data.Maintenance;
using Snugshelf.Data.Sqlite.Backup;
using Snugshelf.Data.Search;
using Snugshelf.Data.Sqlite.Maintenance;
using Snugshelf.Data.Sqlite.Search;

namespace Snugshelf.Data.Sqlite;

/// <summary>SQLite, die Option für Einzelinstallationen (DATABASE.md „SQLite: Schutzmaßnahmen“).</summary>
public sealed class SqliteProvider(
    string databasePath,
    string mountsFile = NetworkFileSystemDetector.ProcMounts,
    int lockWaitSeconds = SqliteProvider.LockWaitSeconds) : IDatabaseProvider
{
    /// <summary>
    /// Wie lange ein Befehl höchstens auf die Sperre wartet (D68). Microsoft.Data.Sqlite wiederholt <c>SQLITE_BUSY</c>
    /// selbst bis zum <c>DefaultTimeout</c> der Verbindung, auch für <c>BEGIN IMMEDIATE</c>; <c>busy_timeout</c> in
    /// <see cref="PragmaInterceptor.Pragmas"/> ist nur die Wartezeit je Versuch. Gleicher Wert wie der Standard von Npgsql.
    /// </summary>
    public const int LockWaitSeconds = 30;

    /// <summary><c>SQLITE_CONSTRAINT_FOREIGNKEY</c>, the extended result code of a foreign key violation.</summary>
    public const int ForeignKeyConstraintError = 787;

    /// <summary>Dateiname des Start-Locks neben der DB. Nicht zu verwechseln mit <c>/config/database.lock</c>.</summary>
    public const string InstanceLockSuffix = ".instance-lock";

    public DatabaseKind Kind => DatabaseKind.Sqlite;

    public string DatabasePath { get; } = databasePath;

    public string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DatabasePath,
        ForeignKeys = true,
        Pooling = true,
        DefaultTimeout = lockWaitSeconds,
    }.ToString();

    public void ConfigureDbContext(DbContextOptionsBuilder options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.UseSqlite(ConnectionString, o => o.MigrationsAssembly(typeof(SqliteProvider).Assembly.GetName().Name));
        options.AddInterceptors(PragmaInterceptor.Instance);
    }

    public void ConfigureConventions(ModelConfigurationBuilder configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        // SQLite sortiert DateTimeOffset nicht nativ: UTC-Ticks als INTEGER (DATABASE.md „Modell-Regeln“).
        configuration.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
    }

    public void CustomizeModel(ModelBuilder model)
    {
        // Die FTS5-Tabelle ItemSearch steht nicht im Modell, nur in der Migration AddPlayHistory (Raw SQL).
    }

    public async Task<DatabaseServerCheck> CheckServerAsync(CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        try
        {
            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            var description = $"SQLite {connection.ServerVersion} at {DatabasePath}";

            if (NetworkFileSystemDetector.Detect(DatabasePath, mountsFile) is { } fs)
            {
                warnings.Add($"The SQLite database {DatabasePath} is on a network or FUSE file system ({fs}). Locking and fsync are "
                    + "unreliable there and the database can get corrupted. Move it to a local disk or use PostgreSQL.");
            }
            return new DatabaseServerCheck(true, description, [], warnings);
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return DatabaseServerCheck.Unreachable(DatabasePath, $"Cannot open the SQLite database {DatabasePath}: {e.Message}");
        }
    }

    public Task<IReadOnlyList<string>> PrepareSchemaAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);

    public IInstanceLock CreateInstanceLock() => new SqliteInstanceLock(DatabasePath + InstanceLockSuffix);

    public IDatabaseBackup CreateBackup() => new SqliteBackup(this);

    public IDatabaseMaintenance CreateMaintenance() => new SqliteMaintenance(this);

    public ISearchIndex CreateSearchIndex() => new SqliteSearchIndex();

    public bool IsForeignKeyViolation(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException { SqliteExtendedErrorCode: ForeignKeyConstraintError })
                return true;
        }
        return false;
    }

    public async Task<DatabaseHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return new DatabaseHealth(true);
        }
        catch (SqliteException e)
        {
            return new DatabaseHealth(false, e.Message);
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await PragmaInterceptor.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Bei jeder Verbindung, auch denen der CLI neben dem laufenden Server (D38).</summary>
    internal sealed class PragmaInterceptor : DbConnectionInterceptor
    {
        public static readonly PragmaInterceptor Instance = new();

        public const string Pragmas = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            ArgumentNullException.ThrowIfNull(connection);
            using var command = connection.CreateCommand();
            command.CommandText = Pragmas;
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(connection);
            await ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
        }

        public static async Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Pragmas;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Zeitpunkt als UTC-Ticks, zurück immer mit Offset 0.</summary>
public sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));
