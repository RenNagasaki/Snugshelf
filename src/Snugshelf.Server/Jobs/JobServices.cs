using Snugshelf.Core.Jobs;

namespace Snugshelf.Server.Jobs;

public static class JobServices
{
    /// <summary>Scheduler als <see cref="IJobScheduler"/> und Hosted Service (startet nach den Startschritten, Schritt 15).</summary>
    public static IServiceCollection AddSnugshelfJobs(this IServiceCollection services)
    {
        services.AddSingleton<Startup.StartupCompletion>();
        services.AddSingleton<JobScheduler>();
        services.AddSingleton<IJobScheduler>(sp => sp.GetRequiredService<JobScheduler>());
        services.AddHostedService(sp => sp.GetRequiredService<JobScheduler>());
        return services;
    }
}
