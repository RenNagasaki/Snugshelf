using Npgsql;
using Snugshelf.Data.Maintenance;

namespace Snugshelf.Data.Postgres.Maintenance;

/// <summary>
/// Postgres: <c>VACUUM (ANALYZE)</c> über die ganze Datenbank, auf einer eigenen, nicht gepoolten Verbindung ohne
/// Transaktion (<c>VACUUM</c> geht in keiner). Es sperrt Schreiber nicht, nur DDL derselben Tabelle wartet. Tabellen
/// anderer Rollen überspringt Postgres mit einer Warnung, das ist kein Fehler. Ohne Zeitgrenze, abgebrochen wird nur
/// über das Token (Herunterfahren).
/// </summary>
public sealed class PostgresMaintenance(PostgresProvider provider) : IDatabaseMaintenance
{
    public const string ApplicationName = "snugshelf-maintenance";

    public async Task<IReadOnlyDictionary<string, long>> RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new NpgsqlConnection(PostgresProvider.Unpooled(provider.ConnectionString, ApplicationName));
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var vacuum = new NpgsqlCommand("VACUUM (ANALYZE)", connection) { CommandTimeout = 0 };
            await vacuum.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return new Dictionary<string, long>();
        }
        catch (NpgsqlException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DatabaseMaintenanceException($"VACUUM (ANALYZE) on {PostgresProvider.Describe(provider.ConnectionString)} failed: {e.Message}", e);
        }
    }
}
