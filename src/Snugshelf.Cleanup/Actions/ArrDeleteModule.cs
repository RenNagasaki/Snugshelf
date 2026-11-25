using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Cleanup.Actions;

/// <summary>Modul-Methode des Plans <c>m4-arr-delete</c> (DeleteViaArr als Zustandsautomat, Unmonitor-Pflichten). Welle 0: leer, der Plan registriert hier.</summary>
public static class ArrDeleteModule
{
    public static IServiceCollection AddSnugshelfCleanupArrDelete(this IServiceCollection services) => services;
}
