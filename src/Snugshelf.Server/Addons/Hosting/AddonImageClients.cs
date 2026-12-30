using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Metadata.Http;
using Snugshelf.Server.Addons.Downloads;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// The image client of <c>snugshelf.tmdb</c>: no redirects, so a redirect answer reaches the addon as such, no proxy, and
/// only addresses <see cref="IAddonAddressCheck"/> allows, checked on the address really connected to
/// (<see cref="SafeDownloader"/>). A refused address surfaces as <see cref="HttpRequestException"/>. Every other addon
/// client keeps the default handler.
/// </summary>
public static class AddonImageClients
{
    public static readonly string TmdbImages = AddonHttpClients.NameOf(ReservedProviders.TmdbAddonId, "images");

    public static IServiceCollection AddAddonImageClients(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHttpClient(TmdbImages).ConfigurePrimaryHttpMessageHandler(sp =>
        {
            var check = sp.GetRequiredService<IAddonAddressCheck>();
            return SafeDownloader.CreateHandler(followRedirects: false, check.ResolveAsync, check.IsBlocked);
        });
        return services;
    }
}
