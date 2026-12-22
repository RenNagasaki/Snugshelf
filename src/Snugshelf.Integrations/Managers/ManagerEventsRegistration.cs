using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Integrations.Managers;

public static class ManagerEventsRegistration
{
    /// <summary>
    /// The generic partial scan debouncer of the media manager events (decision 9) as a hosted service. Idempotent.
    /// <see cref="IServiceEventsFactory"/> is registered by the addon host.
    /// </summary>
    public static IServiceCollection AddManagerEvents(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(d => d.ServiceType == typeof(ManagerScanDebouncer)))
            return services;
        services.AddOptions<ManagerScanOptions>();
        services.AddSingleton<ManagerScanDebouncer>();
        services.AddHostedService(sp => sp.GetRequiredService<ManagerScanDebouncer>());
        return services;
    }
}
