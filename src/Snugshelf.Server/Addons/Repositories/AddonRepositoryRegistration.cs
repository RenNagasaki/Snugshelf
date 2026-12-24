using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Jobs;
using Snugshelf.Server.Addons.Downloads;
using Snugshelf.Server.Timers;

namespace Snugshelf.Server.Addons.Repositories;

public static class AddonRepositoryRegistration
{
    /// <summary>
    /// Downloads, repositories, publisher keys, the update resolver, the job <c>addon-update-check</c> and its daily
    /// timer. A second call adds nothing, so a test host may call it next to the host registration.
    /// </summary>
    public static IServiceCollection AddAddonRepositories(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(IAddonDownloader)))
            return services;
        services.TryAddSingleton<IAddonAddressCheck, AddonAddressCheck>();
        services.AddHttpClient(AddonDownloader.HttpClientName, c =>
            {
                c.Timeout = Timeout.InfiniteTimeSpan;
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Snugshelf");
            })
            .ConfigurePrimaryHttpMessageHandler(sp => AddonDownloader.CreatePrimaryHandler(sp.GetRequiredService<IAddonAddressCheck>()));
        services.AddSingleton<IAddonDownloader, AddonDownloader>();
        services.AddSingleton<AddonIndexReader>();
        services.AddSingleton<IAddonRepositoryService, AddonRepositoryService>();
        services.AddSingleton<IAddonPublisherKeyService, AddonPublisherKeyService>();
        services.AddSingleton<IAddonUpdateService, AddonUpdateService>();
        services.AddSingleton<IJobHandler, AddonUpdateCheckJob>();
        services.AddSingleton<IScheduledTimer, AddonUpdateCheckTimer>();
        return services;
    }
}
