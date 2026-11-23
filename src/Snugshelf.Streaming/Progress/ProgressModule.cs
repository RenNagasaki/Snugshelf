using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Home;

namespace Snugshelf.Streaming.Progress;

/// <summary>
/// DI des Plans <c>m3-progress</c> (Fortschritt, Gesehen-Schwelle, Hubs „Weiterschauen“/„Nächste Folge“, Historie). Aufgerufen
/// von <c>StreamingModule.AddSnugshelfStreaming</c> nach den Welle-0- und Welle-1-Registrierungen (M3 Welle 0d).
/// </summary>
public static class ProgressModule
{
    public static IServiceCollection AddSnugshelfProgress(this IServiceCollection services)
    {
        services.AddSingleton<ProgressSink>();
        services.AddSingleton<IPlaybackProgressSink>(sp => sp.GetRequiredService<ProgressSink>());
        services.AddSingleton<IHomeHub, ContinueWatchingHub>();
        services.AddSingleton<IHomeHub, NextUpHub>();
        services.AddSingleton<IPlayHistory, PlayHistory>();
        return services;
    }
}
