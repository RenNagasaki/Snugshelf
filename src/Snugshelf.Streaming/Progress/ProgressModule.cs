using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.Progress;

/// <summary>
/// DI des Plans <c>m3-progress</c> (Fortschritt, Gesehen-Schwelle, Hubs „Weiterschauen“/„Nächste Folge“, Historie). Aufgerufen
/// von <c>StreamingModule.AddSnugshelfStreaming</c> nach den Welle-0- und Welle-1-Registrierungen (M3 Welle 0d). Welle 0d
/// registriert nichts: der Plan trägt hier <c>IPlaybackProgressSink</c>, die <c>IHomeHub</c>s und den Lesedienst der Historie ein.
/// </summary>
public static class ProgressModule
{
    public static IServiceCollection AddSnugshelfProgress(this IServiceCollection services) => services;
}
