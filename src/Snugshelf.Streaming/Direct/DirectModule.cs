using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.Direct;

/// <summary>
/// DI des Plans <c>m3-direct</c> (Entscheidungs-Engine, Direct Play, Untertitel als WebVTT). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen, eine spätere Registrierung ersetzt den Durchstich (Welle 0b, H-10). Welle 0b leer.
/// </summary>
public static class DirectModule
{
    public static IServiceCollection AddSnugshelfDirectPlay(this IServiceCollection services) => services;
}
