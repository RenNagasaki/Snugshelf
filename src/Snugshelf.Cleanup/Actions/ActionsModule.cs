using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Cleanup.Actions;

/// <summary>Modul-Methode des Plans <c>m4-actions</c> (MoveToTrash, Restore, trash-purge, DeleteFiles, Sicherheitsnetze). Welle 0: leer, der Plan registriert hier.</summary>
public static class ActionsModule
{
    public static IServiceCollection AddSnugshelfCleanupActions(this IServiceCollection services) => services;
}
