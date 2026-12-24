using Snugshelf.Core.Jobs;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Server.Addons.DataDeletion;

public static class AddonDataDeletionRegistration
{
    /// <summary>
    /// The preconditions of deleting a removed addon's data and the job <c>addon-delete-data</c>. A second call adds
    /// nothing, so a test host may call it next to the host registration.
    /// </summary>
    public static IServiceCollection AddAddonDataDeletion(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(AddonDataDeletion)))
            return services;
        services.AddExternalServiceChanges();
        services.AddSingleton<AddonDataDeletion>();
        services.AddSingleton<IAddonDataDeletion>(sp => sp.GetRequiredService<AddonDataDeletion>());
        services.AddSingleton<IJobHandler, AddonDeleteDataJob>();
        return services;
    }
}
