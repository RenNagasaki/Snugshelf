using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// DI of the catalogue providers of <c>Snugshelf.Metadata</c> (contract 1.4.0, D169): the built-in catalogue providers,
/// registered through <see cref="IBuiltInCatalogueProvider"/>.
/// </summary>
public static class CatalogueProviderServices
{
    public static IServiceCollection AddCatalogueProviderServices(this IServiceCollection services)
    {
        services.AddSingleton<TmdbCatalogueProvider>();
        services.AddSingleton<IBuiltInCatalogueProvider>(sp => sp.GetRequiredService<TmdbCatalogueProvider>());
        services.AddSingleton<CatalogueAccess>();
        return services;
    }
}
