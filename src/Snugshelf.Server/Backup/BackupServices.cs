namespace Snugshelf.Server.Backup;

/// <summary>
/// DI für Backup und Restore (M1 Welle 1, Plan <c>backup</c>): Job-Handler <c>backup</c>, Restore-Nachlauf (Startschritt 9).
/// Der Host ruft das schon auf, der Plan trägt hier ein.
/// </summary>
public static class BackupServices
{
    public static IServiceCollection AddSnugshelfBackup(this IServiceCollection services) => services;
}
