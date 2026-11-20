using Snugshelf.Core.Data;
using Snugshelf.Data;
using Snugshelf.Data.Backup;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Startup;

namespace Snugshelf.Server.Database;

/// <summary>Wofür die DB geöffnet wird. Bestimmt Schritt 8 und die Meldung beim Start-Lock.</summary>
public enum DatabaseStartupMode
{
    /// <summary>Serverstart: migriert bei <c>Database:AutoMigrate=true</c>, sonst Abbruch mit Hinweis auf <c>db upgrade</c>.</summary>
    Server,

    /// <summary>Serverstart mit <c>Database:AutoMigrate=false</c>.</summary>
    ServerWithoutAutoMigrate,

    /// <summary><c>snugshelf db upgrade</c> bei gestopptem Server: migriert immer, vorher Backup wie der Start (D50).</summary>
    Upgrade,

    /// <summary>Übrige DB-Befehle der CLI (D50): nur prüfen, bei abweichendem Schema Abbruch.</summary>
    Command,

    /// <summary>
    /// <c>snugshelf db restore</c>: nur die Schritte 4 bis 6. Keine Prüfung der Restore-Marke (Schritt 7) und des
    /// Schemas (Schritt 8), der Restore stellt das Schema des Archivs her und prüft selbst (D50, D52).
    /// </summary>
    Restore,
}

/// <summary>Meldungen der Startschritte. Host: Log, CLI: stdout/stderr.</summary>
public interface IStartupReporter
{
    void Info(string message);

    void Warning(string message);

    void Error(string message);
}

/// <summary>
/// Startschritte 4, 5, 6 und 8 (ARCHITECTURE §9, DATABASE.md) für Host und CLI: 4) DB verbinden, Version, Pooler,
/// Netz-FS, 5) Start-Lock (D26), 6) Provider gegen <c>/config/database.lock</c>, 8) Migration bzw. Prüfung, dabei
/// <c>pg_trgm</c>, bei neuer DB danach <c>database.lock</c> und Meta-Zeile. 7) Restore-Marke <c>InProgress</c> → Abbruch
/// (D52). Vor einer Migration einer DB mit Schema läuft <paramref name="backupBeforeMigration"/> (M1, GAP-5), ohne ihn
/// (z. B. <c>db upgrade --no-backup</c>) wird ohne Backup migriert.
/// Gibt <see cref="ExitCodes.Ok"/> oder den Abbruch-Code. Den Lock hält danach der Aufrufer (Host: bis zum Ende).
/// </summary>
/// <param name="backupBeforeMigration">Erzeugt das Archiv und gibt seinen Pfad zurück, wirft bei Fehlern.</param>
public sealed class DatabaseStartup(
    IDatabaseProvider provider,
    IInstanceLock instanceLock,
    DatabaseMigrator migrator,
    ProviderLockFile lockFile,
    IStartupReporter reporter,
    Func<CancellationToken, Task<string>>? backupBeforeMigration = null)
{
    /// <param name="takeLock">
    /// Befehle für den gestoppten Server holen den Start-Lock selbst (D41). Befehle neben dem laufenden Server
    /// (z. B. <c>admin reset-password</c>, D38) lassen ihn aus.
    /// </param>
    public async Task<int> RunAsync(DatabaseStartupMode mode, bool takeLock = true, CancellationToken cancellationToken = default)
    {
        var kind = provider.Kind;

        // 4) Verbinden und prüfen.
        var check = await provider.CheckServerAsync(cancellationToken).ConfigureAwait(false);
        foreach (var warning in check.Warnings)
            reporter.Warning(warning);
        foreach (var error in check.Errors)
            reporter.Error(error);
        if (!check.Reachable)
            return ExitCodes.DatabaseUnavailable;
        if (!check.IsOk)
            return ExitCodes.Config;
        reporter.Info($"Database: {check.Description}");

        // 5) Start-Lock.
        if (takeLock && !await instanceLock.TryAcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            reporter.Error(mode is DatabaseStartupMode.Server or DatabaseStartupMode.ServerWithoutAutoMigrate
                ? "Another Snugshelf instance holds the start lock of this database. Only one instance may use a database (D26): "
                  + "stop the other one first (Kubernetes: replicas 1 and strategy Recreate)."
                : "The Snugshelf server is running on this database. This command needs a stopped server: stop it, run the command, start it again.");
            return ExitCodes.InstanceLocked;
        }

        // 6) Provider gegen database.lock.
        var recorded = lockFile.Read();
        if (recorded is not null && (!DatabaseKinds.TryParse(recorded, out var recordedKind) || recordedKind != kind))
        {
            reporter.Error($"{lockFile.Path} says this installation uses '{recorded}', but Database:Provider is '{kind.Name()}'. "
                + "Switching the database needs the migration tool ('snugshelf db migrate', not available yet). "
                + "Snugshelf does not create an empty second database. Set Database:Provider back to the recorded one.");
            return ExitCodes.Config;
        }

        if (mode == DatabaseStartupMode.Restore)
            return ExitCodes.Ok;

        // 7) Restore-Marke InProgress: ein Restore ist nicht fertig geworden (D52).
        RestoreMarker? marker;
        try
        {
            marker = await provider.CreateBackup().ReadMarkerAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Jeder Fehler beim Lesen der Marke ist ein Abbruch mit Meldung.
        catch (Exception e)
#pragma warning restore CA1031
        {
            reporter.Error($"Cannot read the restore marker: {e.Message}");
            return ExitCodes.DatabaseUnavailable;
        }
        if (marker is { State: RestoreMarkerState.InProgress })
        {
            reporter.Error(RestoreInProgressMessage(marker));
            return BackupExitCodes.RestoreInProgress;
        }

        // 8) Migration bzw. Prüfung.
        SchemaState state;
        try
        {
            state = await migrator.GetStateAsync(cancellationToken).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Jeder Fehler beim Lesen des Schemas ist ein Abbruch mit Meldung.
        catch (Exception e)
#pragma warning restore CA1031
        {
            reporter.Error($"Cannot read the migration history: {e.Message}");
            return ExitCodes.DatabaseUnavailable;
        }

        if (state.IsNewerThanImage)
        {
            reporter.Error($"The database has migrations this version of Snugshelf does not know ({string.Join(", ", state.Unknown)}): "
                + "it was upgraded by a newer version. Downgrades are not supported (D50): use the newer image, or restore the backup "
                + "from before the upgrade.");
            return ExitCodes.SchemaMismatch;
        }

        if (state.Pending.Count > 0)
        {
            switch (mode)
            {
                case DatabaseStartupMode.ServerWithoutAutoMigrate:
                    reporter.Error($"{state.Pending.Count} pending database migration(s) and Database:AutoMigrate=false. "
                        + "Stop the server, run 'snugshelf db upgrade', then start it again.");
                    return ExitCodes.SchemaMismatch;
                case DatabaseStartupMode.Command:
                    reporter.Error($"The database schema does not match this version ({state.Pending.Count} pending migration(s)). "
                        + "Start the server once (or run 'snugshelf db upgrade'), then repeat the command.");
                    return ExitCodes.SchemaMismatch;
            }

            var prepareErrors = await provider.PrepareSchemaAsync(cancellationToken).ConfigureAwait(false);
            foreach (var error in prepareErrors)
                reporter.Error(error);
            if (prepareErrors.Count > 0)
                return ExitCodes.Config;

            // Vorher ein Backup (DATABASE „Migrationen“), nicht bei einer DB ohne Schema (erster Start, GAP-5).
            if (!state.IsNew && backupBeforeMigration is not null)
            {
                try
                {
                    var archive = await backupBeforeMigration(cancellationToken).ConfigureAwait(false);
                    reporter.Info($"Backup before the migration: {archive}");
                }
#pragma warning disable CA1031 // Jeder Fehler des Backups bricht vor der Migration ab, die Meldung nennt ihn.
                catch (Exception e) when (e is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    reporter.Error($"The backup before the database migration failed, nothing was migrated: {e.Message} "
                        + "Check Backup:Path and the free space there. To migrate without a backup, stop the server and run "
                        + "'snugshelf db upgrade --no-backup'.");
                    return BackupExitCodes.BackupFailed;
                }
            }
            reporter.Info($"Applying {state.Pending.Count} database migration(s): {string.Join(", ", state.Pending)}");
            try
            {
                await migrator.MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Die Meldung soll den Grund nennen, der Prozess endet mit eigenem Code.
            catch (Exception e)
#pragma warning restore CA1031
            {
                reporter.Error($"Database migration failed: {e.Message}");
                return ExitCodes.MigrationFailed;
            }
        }

        if (mode == DatabaseStartupMode.Command)
            return ExitCodes.Ok;

        var stored = await migrator.EnsureDatabaseInfoAsync(kind, cancellationToken).ConfigureAwait(false);
        if (!DatabaseKinds.TryParse(stored, out var storedKind) || storedKind != kind)
        {
            reporter.Error($"The database was set up for provider '{stored}', not '{kind.Name()}'.");
            return ExitCodes.Config;
        }

        if (recorded is null)
        {
            if (!state.IsNew)
                reporter.Warning($"{lockFile.Path} was missing for an existing database, writing it again ({kind.Name()}).");
            lockFile.Write(kind);
        }
        return ExitCodes.Ok;
    }

    /// <summary>Meldung bei Marke <c>InProgress</c>: nennt das <c>pre-restore</c>-Archiv bzw. warum es keins gibt (D52).</summary>
    public static string RestoreInProgressMessage(RestoreMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        return $"A database restore started at {marker.CreatedAt:u} did not finish (restore marker InProgress). The server and all "
            + "database commands except 'snugshelf db restore' refuse to run. Run 'snugshelf db restore <archive>' again with the "
            + "same archive to finish it. "
            + (marker.PreRestoreArchive is { } archive
                ? $"The state before the restore is in the pre-restore archive {archive}."
                : "There is no pre-restore archive (the target database was empty, or --no-safety-backup was used).");
    }
}

public sealed partial class LoggerStartupReporter(ILogger logger) : IStartupReporter
{
    public void Info(string message) => LogInfo(logger, message);

    public void Warning(string message) => LogWarning(logger, message);

    public void Error(string message) => LogError(logger, message);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Message}")]
    private static partial void LogInfo(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Message}")]
    private static partial void LogWarning(ILogger logger, string message);

    [LoggerMessage(Level = LogLevel.Critical, Message = "Startup aborted: {Message}")]
    private static partial void LogError(ILogger logger, string message);
}

public sealed class TextWriterStartupReporter(TextWriter output, TextWriter error) : IStartupReporter
{
    public void Info(string message) => output.WriteLine(message);

    public void Warning(string message) => error.WriteLine("warning: " + message);

    public void Error(string message) => error.WriteLine("error: " + message);
}
