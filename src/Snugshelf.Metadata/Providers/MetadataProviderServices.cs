using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Metadata.Providers.Tmdb;

namespace Snugshelf.Metadata.Providers;

/// <summary>
/// DI of the metadata providers of <c>Snugshelf.Metadata</c> (contract 1.4.0, D169): the TMDB services and the built-in
/// metadata providers, registered through <see cref="IBuiltInMetadataProvider"/>.
/// </summary>
public static class MetadataProviderServices
{
    public static IServiceCollection AddMetadataProviderServices(this IServiceCollection services)
    {
        services.AddTmdbServices();
        services.AddSingleton<TmdbProviderImages>();
        services.AddSingleton<IBuiltInMetadataProvider, Nfo.NfoMetadataProvider>();
        services.AddSingleton<IBuiltInMetadataProvider, TmdbMetadataProvider>();
        return services;
    }
}
