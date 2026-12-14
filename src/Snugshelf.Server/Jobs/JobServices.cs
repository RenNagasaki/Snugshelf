using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Server.Jobs.Housekeeping;
using Snugshelf.Server.Jobs.Nightly;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Jobs;

public static class JobServices
{
    /// <summary>
    /// Scheduler als <see cref="IJobScheduler"/> und Hosted Service (startet nach den Startschritten, Schritt 15), dazu die
    /// Jobs des Hosts <c>housekeeping</c> (samt den Schritten aus <c>Data</c>) und <c>db-maintenance</c> und die nächtliche Kette.
    /// </summary>
    public static IServiceCollection AddSnugshelfJobs(this IServiceCollection services)
    {
        services.AddSingleton<Startup.StartupCompletion>();
        services.TryAddSingleton<IJobKindCatalog>(CoreJobKindCatalog.Instance);
        services.AddSingleton<JobScheduler>();
        services.AddSingleton<IJobScheduler>(sp => sp.GetRequiredService<JobScheduler>());
        services.AddHostedService(sp => sp.GetRequiredService<JobScheduler>());

        services.AddSnugshelfHousekeepingSteps();
        services.AddSingleton<IJobHandler, HousekeepingJobHandler>();
        services.AddSingleton<IJobHandler, DbMaintenanceJobHandler>();
        services.AddSingleton<IScheduledTimer, NightlyChain>();
        return services;
    }
}
