using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex;

internal static class AccountRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddSingleton<PlexTvApi>();
        builder.Services.AddSingleton<PlexWatchlists>();
        builder.Services.AddSingleton<PlexAccountProfiles>();
        builder.Services.AddSingleton<PlexSelfImport>();
        builder.AddImportWatchlists<PlexWatchlists>(PlexNames.Source);
        builder.AddImportAccountProfiles<PlexAccountProfiles>(PlexNames.Source);
        builder.AddImportSelfImport<PlexSelfImport>(PlexNames.Source);
    }
}
