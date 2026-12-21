using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Metadata.Providers.Tmdb;

/// <summary>DI of the TMDB code: the client provider (<c>null</c> client without a key) and the TMDB image form.</summary>
public static class TmdbServices
{
    public static IServiceCollection AddTmdbServices(this IServiceCollection services)
    {
        services.AddSingleton<ITmdbClientProvider, TmdbClientProvider>();
        return services;
    }
}
