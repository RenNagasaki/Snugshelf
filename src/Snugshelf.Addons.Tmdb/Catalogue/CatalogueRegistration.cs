using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb;

internal static class CatalogueRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The host adds a provider as transient unless it is registered already, and resolves it in a new scope per call.
        builder.Services.AddSingleton<TmdbAiredSeasons>();
        builder.Services.AddSingleton<TmdbCatalogueProvider>();
        builder.AddCatalogueProvider<TmdbCatalogueProvider>(TmdbNames.ProviderId);
    }
}
