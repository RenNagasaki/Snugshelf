using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Server.Addons.Install;

namespace Snugshelf.Server.Addons.Startup;

public static class AddonStartupRegistration
{
    /// <summary>The start steps before the loader; replaces the default <see cref="NoAddonPreLoad"/> in either call order.</summary>
    public static IServiceCollection AddAddonStartup(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<FirstPartyPreLoad>();
        services.Replace(ServiceDescriptor.Singleton<IAddonPreLoad, AddonPreLoad>());
        return services;
    }
}
