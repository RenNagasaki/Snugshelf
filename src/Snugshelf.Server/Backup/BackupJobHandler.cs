using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Notices;

namespace Snugshelf.Server.Backup;

/// <summary>Fehlercodes und Hinweis-Codes von Backup und Restore.</summary>
public static class BackupErrors
{
    /// <summary><see cref="Job.Error"/> eines gescheiterten <c>backup</c>-Jobs und Code des Admin-Hinweises.</summary>
    public const string Failed = "backup.failed";

    /// <summary>Admin-Hinweis des Nachlaufs (Startschritt 9, D52).</summary>
    public const string Restored = "db.restored";
}

/// <summary>
/// Exit-Codes von Backup und Restore, ergänzend zu <see cref="Startup.ExitCodes"/> (DATABASE „Start-Lock“, DEPLOYMENT).
/// </summary>
public static class BackupExitCodes
{
    /// <summary>Restore gescheitert oder abgelehnt (Archiv unlesbar, falsche Passphrase, Abgleich mit dem Manifest).</summary>
    public const int RestoreFailed = 1;

    /// <summary>Backup vor der Migration gescheitert (Startschritt 8, <c>db upgrade</c>), nichts migriert (GAP-5).</summary>
    public const int BackupFailed = 71;

    /// <summary>Restore-Marke <c>InProgress</c>: Start und DB-Befehle außer <c>db restore</c> brechen ab (Startschritt 7, D52).</summary>
    public const int RestoreInProgress = 76;
}

/// <summary>
/// Job <c>backup</c> (D54, D57): hält den Lock <c>backup</c> (Rang 10), damit geplante Lösch- und Import-Läufe darauf
/// warten können. Scheitert er, gibt es einen Admin-Hinweis <c>backup.failed</c> und der Job endet mit <c>Failed</c>.
/// </summary>
public sealed partial class BackupJobHandler(BackupService backups, IJobLock locks, IAdminNotices notices, ILogger<BackupJobHandler> logger) : IJobHandler
{
    public string Kind => JobKinds.Backup;

    public async Task RunAsync(IJobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await using var held = await locks.AcquireAsync(JobLockKeys.Backup, cancellationToken).ConfigureAwait(false);
        BackupResult result;
        try
        {
            result = await backups.CreateAsync(BackupArchiveKind.Backup, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogFailed(logger, e, e.Message);
            await notices.RaiseAsync(AdminNoticeSeverity.Error, BackupErrors.Failed, string.Empty,
                $"The backup failed: {e.Message} Check Backup:Path ({backups.BackupDirectory}) and the free space there.", cancellationToken)
                .ConfigureAwait(false);
            throw new JobFailedException(BackupErrors.Failed, e.Message);
        }
        context.ReportProgress(1);
        LogCreated(logger, result.Path);
        if (result.Warning is not null)
            LogWarning(logger, result.Warning);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup written to {Path}")]
    private static partial void LogCreated(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    private static partial void LogWarning(ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backup failed: {Error}")]
    private static partial void LogFailed(ILogger logger, Exception exception, string error);
}
