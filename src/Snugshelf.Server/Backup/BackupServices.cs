using Snugshelf.Core.Jobs;

namespace Snugshelf.Server.Backup;

/// <summary>
/// DI für Backup und Restore (M1, Plan <c>m1-backup</c>): <see cref="BackupService"/> (Job, Backup vor der Migration),
/// Job-Handler <c>backup</c> und der Restore-Nachlauf (Startschritt 9). <c>db backup</c>/<c>db restore</c> bauen ihre
/// Dienste selbst (<c>Cli/DbCommand</c>), weil die CLI vor dem Host abzweigt (D41).
/// </summary>
public static class BackupServices
{
    public static IServiceCollection AddSnugshelfBackup(this IServiceCollection services)
    {
        services.AddSingleton<BackupService>();
        services.AddSingleton<IJobHandler, BackupJobHandler>();
        services.AddSingleton<RestoreFollowUp>();
        return services;
    }
}
