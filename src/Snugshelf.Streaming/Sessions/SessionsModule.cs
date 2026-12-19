using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Streaming.Sessions;

/// <summary>
/// DI des Plans <c>m3-sessions</c> (Register mit Limits, Zuständen und Timer-Logik (D30, D32, D35)). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen (Welle 0b, H-10). Das Register selbst ist schon <see cref="SessionRegistry"/> (Welle 0 registriert
/// die Klasse, dieser Plan hat sie ausgebaut). M6 wave 0d: the same instance also serves <see cref="ISessionTransitions"/>.
/// </summary>
public static class SessionsModule
{
    public static IServiceCollection AddSnugshelfSessions(this IServiceCollection services) =>
        services.AddSingleton<ISessionTransitions>(sp => sp.GetRequiredService<SessionRegistry>());

    /// <summary>Folgen einer neuen Generation (<c>IGenerationRaisedStep</c>), in Host und CLI; nur Data-Abhängigkeiten (M-8).</summary>
    public static IServiceCollection AddSnugshelfSessionGenerationSteps(this IServiceCollection services) =>
        services.AddSingleton<IGenerationRaisedStep, SessionRevocationStep>();
}
