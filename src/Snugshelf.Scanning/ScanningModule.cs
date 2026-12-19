using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Jobs;
using Snugshelf.Scanning.Chapters;
using Snugshelf.Scanning.Clips;
using Snugshelf.Scanning.Probing;
using Snugshelf.Scanning.Triggers;

namespace Snugshelf.Scanning;

/// <summary>
/// DI des Moduls <c>Scanning</c> (M1 Welle 1, Plan <c>m1-scan</c>): Job-Handler <c>scan</c>, ffprobe, Zeitplan und Watcher.
/// Der Host ruft das auf, hier wird eingetragen, nicht in <c>SnugshelfHost</c>.
/// </summary>
public static class ScanningModule
{
    public static IServiceCollection AddSnugshelfScanning(this IServiceCollection services)
    {
        // TryAdd: Tests ersetzen die Analyse durch einen Fake, bevor oder nachdem das Modul läuft.
        services.TryAddSingleton<IMediaProbe, FfprobeMediaProbe>();
        services.AddSingleton<ClipTagService>();
        services.AddSingleton<LibraryScanner>();
        services.AddSingleton<ChapterBackfillJob>();
        services.AddSingleton<IJobHandler, ScanJobHandler>();
        services.AddSingleton<IJobHandler, StreamDetailsJobHandler>();
        services.AddSingleton<IModuleJobRecovery, StreamDetailsRecovery>();
        services.AddSingleton<ScanTriggerService>();
        services.AddHostedService(sp => sp.GetRequiredService<ScanTriggerService>());
        return services;
    }
}
