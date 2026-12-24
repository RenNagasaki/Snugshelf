using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Snugshelf.Server.Addons.Loading;

public static class AddonLoadingRegistration
{
    /// <summary>The loader (start step 8a), its signature check, the promotion after the host started and the test seam.</summary>
    public static IServiceCollection AddAddonLoading(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IAddonSignatureCheck, ContentSignatureCheck>();
        services.AddSingleton<IAddonLoader, AddonLoader>();
        services.AddSingleton<AddonPendingPromotions>();
        services.AddHostedService(sp => sp.GetRequiredService<AddonPendingPromotions>());
        services.TryAddSingleton<IAddonLoaderSeam, NoAddonLoaderSeam>();
        return services;
    }
}
