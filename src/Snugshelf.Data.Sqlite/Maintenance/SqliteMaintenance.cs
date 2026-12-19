using System.Globalization;
using Microsoft.Data.Sqlite;
using Snugshelf.Data.Maintenance;

namespace Snugshelf.Data.Sqlite.Maintenance;

/// <summary>
/// SQLite: <c>PRAGMA optimize</c>, dann <c>wal_checkpoint(PASSIVE)</c> (wartet auf niemanden, sperrt keinen Schreiber).
/// Nur wenn <c>PASSIVE</c> alle Seiten des WAL geschrieben hat, folgt <c>wal_checkpoint(TRUNCATE)</c>, das die Datei
/// leert. <c>TRUNCATE</c> hält dabei die Schreibsperre und wartet auf Leser; auf dieser Verbindung gilt dafür ein kurzer
/// <c>busy_timeout</c> (<see cref="TruncateBusyTimeoutMs"/>), damit kein Schreiber länger als nötig wartet. Ist die
/// Datenbank belegt, bleibt das WAL stehen, das ist kein Fehler (nächste Nacht).
/// </summary>
public sealed class SqliteMaintenance(SqliteProvider provider) : IDatabaseMaintenance
{
    /// <summary>Längstes Warten von <c>TRUNCATE</c> auf Leser, in ms (statt der 5 s aller anderen Verbindungen).</summary>
    public const int TruncateBusyTimeoutMs = 200;

    public async Task<IReadOnlyDictionary<string, long>> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Ungepoolt: Der kurze busy_timeout soll nicht mit der Verbindung in den Pool zurück.
            await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder(provider.ConnectionString) { Pooling = false }.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await SqliteProvider.PragmaInterceptor.ApplyAsync(connection, cancellationToken).ConfigureAwait(false);

            await ExecuteAsync(connection, "PRAGMA optimize", cancellationToken).ConfigureAwait(false);
            var passive = await CheckpointAsync(connection, "PASSIVE", cancellationToken).ConfigureAwait(false);
            var counters = new Dictionary<string, long>
            {
                ["wal-pages"] = passive.LogPages,
                ["wal-checkpointed"] = passive.Checkpointed,
                ["wal-truncated"] = 0,
            };
            if (passive is { Busy: false, LogPages: >= 0 } && passive.LogPages == passive.Checkpointed)
            {
                await ExecuteAsync(connection, $"PRAGMA busy_timeout={TruncateBusyTimeoutMs.ToString(CultureInfo.InvariantCulture)}", cancellationToken)
                    .ConfigureAwait(false);
                var truncate = await CheckpointAsync(connection, "TRUNCATE", cancellationToken).ConfigureAwait(false);
                counters["wal-truncated"] = truncate.Busy ? 0 : 1;
            }
            return counters;
        }
        catch (SqliteException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DatabaseMaintenanceException($"SQLite maintenance of {provider.DatabasePath} failed: {e.Message}", e);
        }
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Zeile von <c>wal_checkpoint</c>: belegt (1/0), Seiten im WAL, davon geschrieben (-1, wenn kein WAL).</summary>
    private static async Task<(bool Busy, long LogPages, long Checkpointed)> CheckpointAsync(SqliteConnection connection, string mode, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA wal_checkpoint({mode})";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            return (true, -1, -1);
        return (reader.GetInt64(0) != 0, reader.GetInt64(1), reader.GetInt64(2));
    }
}
