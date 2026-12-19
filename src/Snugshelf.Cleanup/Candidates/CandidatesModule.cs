using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Cleanup.Runs;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Home;

namespace Snugshelf.Cleanup.Candidates;

/// <summary>
/// Modul-Methode des Plans <c>m4-candidates</c>: Handler <c>cleanup-run</c> (<see cref="CleanupRunner"/>, nach dem Gerüst
/// registriert, der zuletzt registrierte gewinnt), Zeitplan, <c>approve</c>, Behalten und Hub „Bald gelöscht“.
/// </summary>
public static class CandidatesModule
{
    public static IServiceCollection AddSnugshelfCleanupCandidates(this IServiceCollection services)
    {
        services.AddSingleton<IJobHandler, CleanupRunner>();
        services.AddSingleton<CleanupRunApproval>();
        services.AddSingleton<CleanupScheduleService>();
        services.AddHostedService(sp => sp.GetRequiredService<CleanupScheduleService>());
        services.AddSingleton<KeepService>();
        services.AddSingleton<IHomeHub, SoonDeletedHub>();
        return services;
    }
}
