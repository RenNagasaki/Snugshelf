namespace Snugshelf.Data.Backup;

/// <summary>
/// Backup und Restore der Datenbank je Provider (DATABASE.md „Backup und Restore“, D50, D52, D55). Nur der DB-Teil:
/// Archiv, Manifest, Schlüssel und Ablauf liegen im Host (<c>Snugshelf.Server/Backup</c>). Raw SQL und Werkzeuge
/// (<c>pg_dump</c>, <c>VACUUM INTO</c>) bleiben in den Provider-Projekten. Die Restore-Marke
/// (<see cref="RestoreMarkerTable"/>) liegt außerhalb des EF-Modells und kommt nie in einen Dump.
/// </summary>
public interface IDatabaseBackup
{
    /// <summary>Name der Dump-Datei im Archiv, je Provider fest (<c>database.pgdump</c>, <c>database.sqlite</c>).</summary>
    string DumpFileName { get; }

    /// <summary>Schreibt einen vollständigen Dump ohne Restore-Marke nach <paramref name="targetFile"/>.</summary>
    Task DumpAsync(string targetFile, CancellationToken cancellationToken);

    /// <summary>
    /// Spielt den Dump ein und legt vorher die Marke <paramref name="marker"/> (<c>InProgress</c>) an. Postgres: Schema
    /// leeren und Marke anlegen in einer Transaktion (S-2), danach <c>pg_restore</c> in die lebende DB. SQLite: alles in
    /// einer neuen Datei neben der DB, die alte bleibt bis <see cref="IStagedRestore.CommitAsync"/> unberührt.
    /// </summary>
    Task<IStagedRestore> StageRestoreAsync(string dumpFile, RestoreMarker marker, CancellationToken cancellationToken);

    /// <summary>Die Marke der DB oder <c>null</c> (auch, wenn es die Tabelle nicht gibt).</summary>
    Task<RestoreMarker?> ReadMarkerAsync(CancellationToken cancellationToken);

    /// <summary>Setzt die vorhandene Marke auf <see cref="RestoreMarkerState.Ready"/> (nach Abgleich und Schlüsseltausch).</summary>
    Task SetMarkerReadyAsync(CancellationToken cancellationToken);

    /// <summary>Löscht die Marke in der Transaktion von <paramref name="db"/> (Nachlauf, Startschritt 9).</summary>
    Task DeleteMarkerAsync(SnugshelfDbContext db, CancellationToken cancellationToken);
}

/// <summary>Ein eingespielter, noch nicht übernommener Restore. Ohne <see cref="CommitAsync"/> verworfen (nur SQLite wirkt das).</summary>
public interface IStagedRestore : IAsyncDisposable
{
    /// <summary><c>__EFMigrationsHistory</c> des eingespielten Stands, aufsteigend.</summary>
    Task<IReadOnlyList<string>> ReadAppliedMigrationsAsync(CancellationToken cancellationToken);

    /// <summary>Übernimmt den Stand als DB (SQLite: <c>rename</c> über die alte Datei). Danach Schlüsseltausch und <c>Ready</c>.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}

public enum RestoreMarkerState
{
    InProgress,
    Ready,
}

/// <summary>
/// Die Restore-Marke (DATA_MODEL <c>snugshelf_restore_pending</c>, D52): höchstens eine Zeile. <see cref="ArchivedAt"/>
/// ist der Datenstand des Archivs, <see cref="PreRestoreArchive"/> der Dateiname des <c>pre-restore</c>-Archivs.
/// </summary>
public sealed record RestoreMarker(
    RestoreMarkerState State,
    DateTimeOffset ArchivedAt,
    bool KeepLogins,
    string? PreRestoreArchive,
    DateTimeOffset CreatedAt);

public static class RestoreMarkerTable
{
    public const string Name = "snugshelf_restore_pending";
}

/// <summary>Backup oder Restore der DB gescheitert, <see cref="Exception.Message"/> nennt den Grund für Betreiber.</summary>
public sealed class DatabaseBackupException : Exception
{
    public DatabaseBackupException()
    {
    }

    public DatabaseBackupException(string message)
        : base(message)
    {
    }

    public DatabaseBackupException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
