using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Cleanup;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Modul-Methode des Plans <c>m4-rules</c> (Auswertung, Vorschau, DryRun, Zählmenge D27, arm/disarm, Vorlagen): ersetzt
/// <c>NoCleanupMatcher</c> durch <see cref="CleanupMatcher"/> (spätere Registrierung gewinnt).
/// </summary>
public static class RulesModule
{
    public static IServiceCollection AddSnugshelfCleanupRules(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryVolumeSpace, LibraryVolumeSpace>();
        services.AddSingleton<CleanupMatcher>();
        services.AddSingleton<ICleanupMatcher>(sp => sp.GetRequiredService<CleanupMatcher>());
        services.AddSingleton<CleanupRuleService>();
        return services;
    }
}
