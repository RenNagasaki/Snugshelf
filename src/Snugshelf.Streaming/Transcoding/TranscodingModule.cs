using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// DI des Plans <c>m3-transcode</c> (Remux und Transcode nach HLS, Fähigkeiten, Selbsttest, Shutdown-Schritt). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen, eine spätere Registrierung ersetzt den Durchstich (Welle 0b, H-10). Welle 0b leer.
/// </summary>
public static class TranscodingModule
{
    public static IServiceCollection AddSnugshelfTranscoding(this IServiceCollection services) => services;
}
