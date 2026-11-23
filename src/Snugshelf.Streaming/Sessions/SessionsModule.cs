using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// DI des Plans <c>m3-sessions</c> (Register mit Limits, Zuständen und Timer-Logik (D30, D32, D35)). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen, eine spätere Registrierung ersetzt den Durchstich (Welle 0b, H-10). Welle 0b leer.
/// </summary>
public static class SessionsModule
{
    public static IServiceCollection AddSnugshelfSessions(this IServiceCollection services) => services;

    /// <summary>Folgen einer neuen Generation (<c>IGenerationRaisedStep</c>), in Host und CLI; nur Data-Abhängigkeiten (M-8).</summary>
    public static IServiceCollection AddSnugshelfSessionGenerationSteps(this IServiceCollection services) => services;
}
