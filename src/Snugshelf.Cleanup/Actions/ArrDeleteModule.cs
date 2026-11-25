using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions.DeleteViaArr;

namespace Snugshelf.Cleanup.Actions;

/// <summary>
/// Modul-Methode des Plans <c>m4-arr-delete</c>: <see cref="DeleteViaArrAction"/> (Zustandsautomat, D20) ersetzt den Platzhalter
/// über die Registrierungsreihenfolge (die zuletzt registrierte Aktion gewinnt), <see cref="ArrUnmonitorProcessor"/> ersetzt
/// <c>NoCleanupUnmonitors</c> (Review B-1).
/// </summary>
public static class ArrDeleteModule
{
    public static IServiceCollection AddSnugshelfCleanupArrDelete(this IServiceCollection services)
    {
        services.AddSingleton<ICleanupAction, DeleteViaArrAction>();
        services.AddSingleton<ICleanupUnmonitors, ArrUnmonitorProcessor>();
        return services;
    }
}
