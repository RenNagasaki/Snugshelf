using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Backup;

namespace Snugshelf.Data.Sqlite.Backup;

/// <summary>
/// SQLite: <c>VACUUM INTO</c> mit <c>PRAGMA integrity_check</c> auf der Kopie (DATABASE.md). Der Restore spielt in eine
/// neue Datei neben der DB ein und gleicht dort ab, die alte bleibt bis <see cref="IStagedRestore.CommitAsync"/>
/// unberührt. Dann <c>wal_checkpoint(TRUNCATE)</c> der alten DB, <c>rename</c> der neuen, übrige <c>-wal</c>/<c>-shm</c>
/// löschen (D52). Die Restore-Marke entfernt schon der Dump aus seiner Kopie, der Restore legt sie neu an.
/// </summary>
public sealed class SqliteBackup(SqliteProvider provider) : IDatabaseBackup
{
    public const string DumpFile = "database.sqlite";

    /// <summary>Endung der Datei, in die ein Restore einspielt. Bleibt sie nach einem Absturz liegen, ist sie wertlos.</summary>
    public const string StagingSuffix = ".restore-staging";

    private const string Marker = RestoreMarkerTable.Name;

    public string DumpFileName => DumpFile;

    public async Task DumpAsync(string targetFile, CancellationToken cancellationToken)
    {
        if (File.Exists(targetFile))
            File.Delete(targetFile);
        try
        {
            await using (var source = await OpenAsync(provider.ConnectionString, cancellationToken).ConfigureAwait(false))
            await using (var vacuum = source.CreateCommand())
            {
                vacuum.CommandText = "VACUUM INTO $target";
                vacuum.Parameters.AddWithValue("$target", targetFile);
                await vacuum.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var copy = await OpenAsync(Unpooled(targetFile), cancellationToken).ConfigureAwait(false);
            await CheckIntegrityAsync(copy, targetFile, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(copy, $"DROP TABLE IF EXISTS {Marker}", cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException e)
        {
            throw new DatabaseBackupException($"SQLite backup of {provider.DatabasePath} failed: {e.Message}", e);
        }
    }

    public async Task<IStagedRestore> StageRestoreAsync(string dumpFile, RestoreMarker marker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(marker);
        var staging = provider.DatabasePath + StagingSuffix;
        DeleteWithSidecars(staging);
        File.Copy(dumpFile, staging);
        try
        {
            await using var connection = await OpenAsync(Unpooled(staging), cancellationToken).ConfigureAwait(false);
            await CheckIntegrityAsync(connection, dumpFile, cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(connection, $"DROP TABLE IF EXISTS {Marker}", cancellationToken, transaction).ConfigureAwait(false);
            await ExecuteAsync(connection,
                $"""
                CREATE TABLE {Marker} ("State" TEXT NOT NULL, "ArchivedAt" INTEGER NOT NULL, "KeepLogins" INTEGER NOT NULL,
                    "PreRestoreArchive" TEXT NULL, "CreatedAt" INTEGER NOT NULL)
                """, cancellationToken, transaction).ConfigureAwait(false);
            await using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    $"""
                    INSERT INTO {Marker} ("State", "ArchivedAt", "KeepLogins", "PreRestoreArchive", "CreatedAt")
                    VALUES ($state, $archivedAt, $keepLogins, $preRestore, $createdAt)
                    """;
                insert.Parameters.AddWithValue("$state", marker.State.ToString());
                insert.Parameters.AddWithValue("$archivedAt", marker.ArchivedAt.UtcTicks);
                insert.Parameters.AddWithValue("$keepLogins", marker.KeepLogins ? 1 : 0);
                insert.Parameters.AddWithValue("$preRestore", (object?)marker.PreRestoreArchive ?? DBNull.Value);
                insert.Parameters.AddWithValue("$createdAt", marker.CreatedAt.UtcTicks);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException e)
        {
            DeleteWithSidecars(staging);
            throw new DatabaseBackupException($"The SQLite archive cannot be restored: {e.Message}", e);
        }
        catch
        {
            DeleteWithSidecars(staging);
            throw;
        }
        return new StagedRestore(provider, staging);
    }

    public async Task<RestoreMarker?> ReadMarkerAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(provider.DatabasePath))
            return null;
        await using var connection = await OpenAsync(provider.ConnectionString, cancellationToken).ConfigureAwait(false);
        if (!await TableExistsAsync(connection, Marker, cancellationToken).ConfigureAwait(false))
            return null;
        await using var command = connection.CreateCommand();
        command.CommandText = $"""SELECT "State", "ArchivedAt", "KeepLogins", "PreRestoreArchive", "CreatedAt" FROM {Marker} LIMIT 1""";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new RestoreMarker(
            Enum.Parse<RestoreMarkerState>(reader.GetString(0)),
            new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
            reader.GetInt64(2) != 0,
            reader.IsDBNull(3) ? null : reader.GetString(3),
            new DateTimeOffset(reader.GetInt64(4), TimeSpan.Zero));
    }

    public async Task SetMarkerReadyAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(provider.ConnectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""UPDATE {Marker} SET "State" = $state""";
        command.Parameters.AddWithValue("$state", nameof(RestoreMarkerState.Ready));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new DatabaseBackupException("The restore marker is missing, cannot set it to Ready.");
    }

    public Task DeleteMarkerAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Marker}", cancellationToken);
    }

    private static string Unpooled(string path) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = SqliteProvider.LockWaitSeconds,
        }.ToString();

    private static async Task<SqliteConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await SqliteProvider.PragmaInterceptor.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static async Task CheckIntegrityAsync(SqliteConnection connection, string file, CancellationToken cancellationToken)
    {
        await using var check = connection.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        var result = Convert.ToString(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        if (!string.Equals(result, "ok", StringComparison.Ordinal))
            throw new DatabaseBackupException($"PRAGMA integrity_check failed for {file}: {result}");
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void DeleteWithSidecars(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(file))
                File.Delete(file);
        }
    }

    private sealed class StagedRestore(SqliteProvider provider, string staging) : IStagedRestore
    {
        private bool _committed;

        public async Task<IReadOnlyList<string>> ReadAppliedMigrationsAsync(CancellationToken cancellationToken)
        {
            await using var connection = await OpenAsync(Unpooled(staging), cancellationToken).ConfigureAwait(false);
            if (!await TableExistsAsync(connection, "__EFMigrationsHistory", cancellationToken).ConfigureAwait(false))
                return [];
            var applied = new List<string>();
            await using var command = connection.CreateCommand();
            command.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                applied.Add(reader.GetString(0));
            return applied;
        }

        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            var target = provider.DatabasePath;
            if (File.Exists(target))
            {
                await using (var old = await OpenAsync(Unpooled(target), cancellationToken).ConfigureAwait(false))
                    await ExecuteAsync(old, "PRAGMA wal_checkpoint(TRUNCATE)", cancellationToken).ConfigureAwait(false);
            }
            SqliteConnection.ClearAllPools();
            // Die Staging-Datei selbst ist nach dem Schließen ohne WAL-Rest (Checkpoint beim letzten Schließen).
            File.Move(staging, target, overwrite: true);
            foreach (var sidecar in new[] { target + "-wal", target + "-shm", staging + "-wal", staging + "-shm" })
            {
                if (File.Exists(sidecar))
                    File.Delete(sidecar);
            }
            _committed = true;
        }

        public ValueTask DisposeAsync()
        {
            if (!_committed)
            {
                SqliteConnection.ClearAllPools();
                DeleteWithSidecars(staging);
            }
            return ValueTask.CompletedTask;
        }
    }
}
