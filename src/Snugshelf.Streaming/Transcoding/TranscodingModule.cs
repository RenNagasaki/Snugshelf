using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// DI des Plans <c>m3-transcode</c> (Remux und Transcode nach HLS, Fähigkeiten, Selbsttest, Shutdown-Schritt). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen, eine spätere Registrierung ersetzt den Durchstich (Welle 0b, H-10): <see cref="TranscodeManager"/>
/// statt <c>NoTranscodeManager</c>, <see cref="TranscodeCapabilitiesProvider"/> statt <c>SoftwareTranscodeCapabilities</c>,
/// dazu die HLS-Fabrik, der Hintergrunddienst und der Shutdown-Schritt.
/// </summary>
public static class TranscodingModule
{
    public static IServiceCollection AddSnugshelfTranscoding(this IServiceCollection services)
    {
        services.AddSingleton<FfmpegFeatures>();
        services.AddSingleton<KeyframeIndex>();
        services.TryAddSingleton<TranscodeProcessOptions>();
        services.AddSingleton<ITranscodeCapabilities, TranscodeCapabilitiesProvider>();
        services.AddSingleton<TranscodeManager>();
        services.AddSingleton<ITranscodeManager>(sp => sp.GetRequiredService<TranscodeManager>());
        services.AddSingleton<ITranscodeSpace>(sp => sp.GetRequiredService<TranscodeManager>());
        services.AddSingleton<IHlsStreams>(sp => sp.GetRequiredService<TranscodeManager>());
        services.AddSingleton<IStreamUrlFactory, HlsUrlFactory>();
        services.AddSingleton<IShutdownStep, TranscodeShutdownStep>();
        services.AddHostedService<TranscodeWorker>();
        return services;
    }
}
