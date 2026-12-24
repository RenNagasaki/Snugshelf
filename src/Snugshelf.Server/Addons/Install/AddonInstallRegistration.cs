using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Snugshelf.Server.Addons.Install;

public static class AddonInstallRegistration
{
    /// <summary>
    /// The installer (a singleton: it holds the live inspections), its test seam and the default pre-load, which the
    /// start steps replace. Everything with <c>TryAdd</c>, so a second call changes nothing.
    /// </summary>
    public static IServiceCollection AddAddonInstall(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAddonInstaller, AddonInstaller>();
        services.TryAddSingleton<IAddonInstallSeam, NoAddonInstallSeam>();
        services.TryAddSingleton<IAddonPreLoad, NoAddonPreLoad>();
        return services;
    }
}
