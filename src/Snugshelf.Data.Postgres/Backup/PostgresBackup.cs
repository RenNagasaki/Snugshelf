using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Snugshelf.Data.Backup;

namespace Snugshelf.Data.Postgres.Backup;

/// <summary>
/// Postgres: <c>pg_dump</c> im Custom-Format, Client passend zur Major-Version des Servers (DATABASE.md). Der Dump lässt
/// die Restore-Marke, Eigentümer, Rechte und Extensions aus: <c>pg_trgm</c> legt der Restore vorher selbst an, so
/// braucht er keine Rechte an Objekten, die ihm nicht gehören (A-2). Leeren heißt: alle Objekte der Rolle im aktuellen
/// Schema löschen, nicht das Schema selbst (das gehört ab PG 15 meist <c>pg_database_owner</c>).
/// </summary>
public sealed class PostgresBackup(PostgresProvider provider, IPostgresClient client) : IDatabaseBackup
{
    public const string DumpFile = "database.pgdump";

    private const string Marker = RestoreMarkerTable.Name;

    public string DumpFileName => DumpFile;

    private string ConnectionString => PostgresProvider.Unpooled(provider.ConnectionString, "snugshelf-backup");

    public async Task DumpAsync(string targetFile, CancellationToken cancellationToken)
    {
        var major = await ServerMajorAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None);
        var result = await client.RunAsync(new PostgresToolCall(
            major,
            "pg_dump",
            ["--format=custom", "--no-owner", "--no-privileges", "--exclude-extension=*", $"--exclude-table=*.{Marker}"],
            PostgresClientEnvironment.From(provider.ConnectionString, "snugshelf-backup"),
            Output: output), cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw new DatabaseBackupException($"pg_dump {major} failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IStagedRestore> StageRestoreAsync(string dumpFile, RestoreMarker marker, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(marker);
        var major = await ServerMajorAsync(cancellationToken).ConfigureAwait(false);

        // S-2: Leeren und Marke InProgress in einer Transaktion. Scheitert das Leeren, bleibt die DB unverändert.
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ClearOwnedObjectsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await WriteMarkerAsync(connection, transaction, marker, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var prepare = await provider.PrepareSchemaAsync(cancellationToken).ConfigureAwait(false);
        if (prepare.Count > 0)
            throw new DatabaseBackupException(string.Join(" ", prepare));

        await using (var input = new FileStream(dumpFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var environment = PostgresClientEnvironment.From(provider.ConnectionString, "snugshelf-restore");
            var result = await client.RunAsync(new PostgresToolCall(
                major,
                "pg_restore",
                ["--no-owner", "--no-privileges", "--single-transaction", "--exit-on-error", "--dbname=" + environment["PGDATABASE"]],
                environment,
                Input: input), cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new DatabaseBackupException($"pg_restore {major} failed with exit code {result.ExitCode}: {result.StandardError.Trim()}");
        }
        return new StagedRestore(this);
    }

    public async Task<RestoreMarker?> ReadMarkerAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        if (!await MarkerTableExistsAsync(connection, cancellationToken).ConfigureAwait(false))
            return null;
        await using var command = new NpgsqlCommand(
            $"""SELECT "State", "ArchivedAt", "KeepLogins", "PreRestoreArchive", "CreatedAt" FROM {Marker} LIMIT 1""", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return null;
        return new RestoreMarker(
            Enum.Parse<RestoreMarkerState>(reader.GetString(0)),
            reader.GetFieldValue<DateTimeOffset>(1),
            reader.GetBoolean(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4));
    }

    public async Task SetMarkerReadyAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand($"""UPDATE {Marker} SET "State" = @state""", connection);
        command.Parameters.AddWithValue("state", nameof(RestoreMarkerState.Ready));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new DatabaseBackupException("The restore marker is missing, cannot set it to Ready.");
    }

    public Task DeleteMarkerAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS {Marker}", cancellationToken);
    }

    /// <summary>Major-Version aus <c>server_version_num</c> (z. B. 180001 → 18).</summary>
    public async Task<int> ServerMajorAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SHOW server_version_num", connection);
        var value = Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        return MajorFromVersionNum(value);
    }

    public static int MajorFromVersionNum(string? versionNum) =>
        int.TryParse(versionNum, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 100000
            ? number / 10000
            : throw new DatabaseBackupException($"Unexpected server_version_num '{versionNum}'.");

    /// <summary>
    /// A-2: Löscht alle Relationen und Collations der aktuellen Rolle im aktuellen Schema (ohne Mitglieder von
    /// Extensions). Bleibt danach eine Relation fremder Eigentümer übrig, bricht der Restore ab (in der Transaktion,
    /// also ohne Änderung): Snugshelf braucht eine eigene DB, deren Objekte der verbundenen Rolle gehören.
    /// </summary>
    private static async Task ClearOwnedObjectsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        const string notExtensionMember = "NOT EXISTS (SELECT 1 FROM pg_depend d WHERE d.objid = {0}.oid AND d.deptype = 'e')";
        var relations = new List<(char Kind, string Name)>();
        await using (var list = new NpgsqlCommand(
            $"""
            SELECT c.relkind, c.relname FROM pg_class c
            WHERE c.relnamespace = quote_ident(current_schema())::regnamespace AND c.relowner = quote_ident(current_user)::regrole
              AND c.relkind IN ('r', 'p', 'f', 'v', 'm', 'S') AND {string.Format(CultureInfo.InvariantCulture, notExtensionMember, "c")}
            """, connection, transaction))
        await using (var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                relations.Add((reader.GetChar(0), reader.GetString(1)));
        }

        // Tabellen zuerst (CASCADE nimmt abhängige Views, Indexe und eigene Sequenzen mit), dann der Rest.
        foreach (var (kind, name) in relations.OrderBy(r => r.Kind is 'r' or 'p' or 'f' ? 0 : 1))
        {
            var type = kind switch
            {
                'r' or 'p' => "TABLE",
                'f' => "FOREIGN TABLE",
                'v' => "VIEW",
                'm' => "MATERIALIZED VIEW",
                _ => "SEQUENCE",
            };
            await ExecuteAsync(connection, transaction, $"DROP {type} IF EXISTS {Quote(name)} CASCADE", cancellationToken).ConfigureAwait(false);
        }

        var collations = new List<string>();
        await using (var list = new NpgsqlCommand(
            $"""
            SELECT c.collname FROM pg_collation c
            WHERE c.collnamespace = quote_ident(current_schema())::regnamespace AND c.collowner = quote_ident(current_user)::regrole
              AND {string.Format(CultureInfo.InvariantCulture, notExtensionMember, "c")}
            """, connection, transaction))
        await using (var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                collations.Add(reader.GetString(0));
        }
        foreach (var name in collations)
            await ExecuteAsync(connection, transaction, $"DROP COLLATION IF EXISTS {Quote(name)} CASCADE", cancellationToken).ConfigureAwait(false);

        var foreign = new List<string>();
        await using (var rest = new NpgsqlCommand(
            $"""
            SELECT c.relname || ' (owner ' || pg_get_userbyid(c.relowner) || ')' FROM pg_class c
            WHERE c.relnamespace = quote_ident(current_schema())::regnamespace AND c.relkind IN ('r', 'p', 'f', 'v', 'm', 'S')
              AND {string.Format(CultureInfo.InvariantCulture, notExtensionMember, "c")}
            ORDER BY c.relname LIMIT 10
            """, connection, transaction))
        await using (var reader = await rest.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                foreign.Add(reader.GetString(0));
        }
        if (foreign.Count > 0)
        {
            throw new DatabaseBackupException("The target database contains objects that belong to another role and cannot be cleared: "
                + string.Join(", ", foreign) + ". Snugshelf needs its own database whose objects belong to the configured user "
                + "(DEPLOYMENT „Backup und Restore“). Nothing was changed.");
        }
    }

    private static async Task WriteMarkerAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, RestoreMarker marker, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, $"DROP TABLE IF EXISTS {Marker}", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            $"""
            CREATE TABLE {Marker} ("State" text NOT NULL, "ArchivedAt" timestamptz NOT NULL, "KeepLogins" boolean NOT NULL,
                "PreRestoreArchive" text NULL, "CreatedAt" timestamptz NOT NULL)
            """, cancellationToken).ConfigureAwait(false);
        await using var insert = new NpgsqlCommand(
            $"""
            INSERT INTO {Marker} ("State", "ArchivedAt", "KeepLogins", "PreRestoreArchive", "CreatedAt")
            VALUES (@state, @archivedAt, @keepLogins, @preRestore, @createdAt)
            """, connection, transaction);
        insert.Parameters.AddWithValue("state", marker.State.ToString());
        insert.Parameters.AddWithValue("archivedAt", marker.ArchivedAt.ToUniversalTime());
        insert.Parameters.AddWithValue("keepLogins", marker.KeepLogins);
        insert.Parameters.AddWithValue("preRestore", (object?)marker.PreRestoreArchive ?? DBNull.Value);
        insert.Parameters.AddWithValue("createdAt", marker.CreatedAt.ToUniversalTime());
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> MarkerTableExistsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT to_regclass('{Marker}') IS NOT NULL", connection);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private sealed class StagedRestore(PostgresBackup owner) : IStagedRestore
    {
        public async Task<IReadOnlyList<string>> ReadAppliedMigrationsAsync(CancellationToken cancellationToken)
        {
            await using var connection = new NpgsqlConnection(owner.ConnectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using (var exists = new NpgsqlCommand("""SELECT to_regclass('"__EFMigrationsHistory"') IS NOT NULL""", connection))
            {
                if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!)
                    return [];
            }
            var applied = new List<string>();
            await using var command = new NpgsqlCommand("""SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" """, connection);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                applied.Add(reader.GetString(0));
            return applied;
        }

        // Postgres spielt direkt in die lebende DB ein, die Marke InProgress deckt einen Abbruch ab (D52).
        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
