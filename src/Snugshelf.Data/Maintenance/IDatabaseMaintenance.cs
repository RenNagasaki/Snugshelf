namespace Snugshelf.Data.Maintenance;

/// <summary>
/// Pflege der Datenbank für den Job <c>db-maintenance</c> (letztes Glied der nächtlichen Kette, D57, D66 Punkt 8,
/// DATABASE.md „Fähigkeiten“). Über <see cref="IDatabaseProvider.CreateMaintenance"/>, Raw SQL nur in den
/// Provider-Projekten. Postgres: <c>VACUUM (ANALYZE)</c> außerhalb einer Transaktion. SQLite: <c>PRAGMA optimize</c>,
/// dann <c>wal_checkpoint(PASSIVE)</c>, <c>TRUNCATE</c> nur, wenn <c>PASSIVE</c> alles geschrieben hat.
/// </summary>
public interface IDatabaseMaintenance
{
    /// <summary>
    /// Führt die Pflege aus. Liefert Zähler für <c>Job.Result</c> (D65, kebab-case, leer, wenn der Provider keine hat).
    /// Wirft <see cref="DatabaseMaintenanceException"/>, wenn die Datenbank die Pflege ablehnt.
    /// </summary>
    Task<IReadOnlyDictionary<string, long>> RunAsync(CancellationToken cancellationToken);
}

/// <summary>Die Datenbank hat die Pflege abgelehnt oder ist daran gescheitert. Die Meldung nennt den Grund ohne Secrets.</summary>
public sealed class DatabaseMaintenanceException : Exception
{
    public DatabaseMaintenanceException()
    {
    }

    public DatabaseMaintenanceException(string message)
        : base(message)
    {
    }

    public DatabaseMaintenanceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
