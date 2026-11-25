using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions.Files;
using Snugshelf.Cleanup.Actions.Trash;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Cleanup.Actions;

/// <summary>
/// Modul-Methode des Plans <c>m4-actions</c>: <c>DeleteFiles</c>, <c>MoveToTrash</c> (ersetzen die Platzhalter, die zuletzt
/// registrierte Aktion gewinnt), Papierkorb (<see cref="TrashService"/>, Handler <c>trash-purge</c>) und das Dateisystem der
/// Bibliotheksordner (<see cref="ILibraryFileSystem"/>, in Tests ersetzbar).
/// </summary>
public static class ActionsModule
{
    public static IServiceCollection AddSnugshelfCleanupActions(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryFileSystem, LibraryFileSystem>();
        services.AddSingleton<CleanupFileSet>();
        services.AddSingleton<ICleanupAction, DeleteFilesAction>();
        services.AddSingleton<ICleanupAction, MoveToTrashAction>();
        services.AddSingleton<TrashService>();
        services.AddSingleton<IJobHandler, TrashPurgeJobHandler>();
        return services;
    }
}
