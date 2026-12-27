using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Server.Addons.FirstParty;

namespace Snugshelf.Server.Addons.Install;

public static class AddonInstallRegistration
{
    /// <summary>
    /// The installer (a singleton: it holds the live inspections), its test seam, the default pre-load, which the
    /// start steps replace, the first-party bundle (read once per start) and the trust source. Everything with
    /// <c>TryAdd</c>, so a second call changes nothing.
    /// </summary>
    public static IServiceCollection AddAddonInstall(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IAddonInstaller, AddonInstaller>();
        services.TryAddSingleton<IAddonInstallSeam, NoAddonInstallSeam>();
        services.TryAddSingleton<IAddonPreLoad, NoAddonPreLoad>();
        services.TryAddSingleton<IFirstPartyBundle, FirstPartyBundle>();
        services.TryAddSingleton<IAddonTrust, AddonTrustSource>();
        return services;
    }
}
