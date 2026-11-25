using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Cleanup.Rules;

/// <summary>Modul-Methode des Plans <c>m4-rules</c> (Auswertung, Vorschau, DryRun, Zählmenge D27, arm/disarm, Vorlagen). Welle 0: leer, der Plan registriert hier.</summary>
public static class RulesModule
{
    public static IServiceCollection AddSnugshelfCleanupRules(this IServiceCollection services) => services;
}
