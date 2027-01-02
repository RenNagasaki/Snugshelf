using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex;

public sealed class PlexAddon : IAddon
{
    public void Configure(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        ClientRegistration.Register(builder);
        HistoryRegistration.Register(builder);
        AccountRegistration.Register(builder);
    }
}
