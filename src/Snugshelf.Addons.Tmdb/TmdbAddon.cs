using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb;

public sealed class TmdbAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        ClientRegistration.Register(builder);
        MetadataRegistration.Register(builder);
        CatalogueRegistration.Register(builder);
        AnimeRegistration.Register(builder);
    }
}
