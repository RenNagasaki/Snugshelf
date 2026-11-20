using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Scanning;

/// <summary>
/// DI des Moduls <c>Scanning</c> (M1 Welle 1, Plan <c>scan</c>). Der Host ruft das schon auf, der Plan trägt hier seine
/// Dienste ein (Job-Handler <c>scan</c>, Watcher) statt in <c>SnugshelfHost</c>.
/// </summary>
public static class ScanningModule
{
    public static IServiceCollection AddSnugshelfScanning(this IServiceCollection services) => services;
}
