using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Actions.DeleteViaManager;
using Snugshelf.Cleanup.Rules;

namespace Snugshelf.Cleanup.Actions;

/// <summary>
/// Module method of the deletion through media managers (plan <c>m4-arr-delete</c>, contract 1.5.0):
/// <see cref="DeleteViaManagerAction"/> (state machine, D20) replaces the placeholder through registration order (the last
/// registered action wins), <see cref="ManagerActionProcessor"/> replaces <c>NoCleanupUnmonitors</c> (review B-1), and
/// <see cref="ManagerOwnership"/> is the one composite of the media managers.
/// </summary>
public static class ManagerDeleteModule
{
    public static IServiceCollection AddSnugshelfCleanupManagerDelete(this IServiceCollection services)
    {
        services.AddSingleton<ManagerOwnership>();
        services.AddSingleton<ICleanupAction, DeleteViaManagerAction>();
        services.AddSingleton<ICleanupUnmonitors, ManagerActionProcessor>();
        return services;
    }
}
