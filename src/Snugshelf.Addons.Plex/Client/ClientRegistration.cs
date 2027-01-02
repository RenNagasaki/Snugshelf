using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Plex;

internal static class ClientRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddSetting(PlexNames.RetryDelaySetting, TimeSpan.FromSeconds(2), CheckRetryDelay);
        builder.Services.AddSingleton<PlexBudget>();
        builder.Services.AddSingleton<PlexClient>();
        builder.Services.AddSingleton<PlexConnectionCache>();
        builder.Services.AddSingleton<PlexGuidCache>();
        builder.Services.AddSingleton<PlexClientIdentity>();
    }

    private static string? CheckRetryDelay(TimeSpan value) =>
        value >= TimeSpan.Zero && value <= PlexRetry.MaxWait ? null : "it is a time span from 0 to 60 seconds.";
}
