using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex;

internal static class HistoryRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<PlexSource>();
        builder.AddImportSource<PlexSource>(PlexNames.Source);
    }
}
