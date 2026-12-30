using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;

namespace Snugshelf.Addons.Tmdb;

internal static class ClientRegistration
{
    public static void Register(IAddonBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddSetting(TmdbNames.ApiKeySetting, "");
        builder.AddSetting(TmdbNames.RetryDelaySetting, TimeSpan.FromSeconds(1), CheckRetryDelay);
        builder.Services.AddSingleton<TmdbBudget>();
        builder.Services.AddSingleton<TmdbClient>();
        builder.Services.AddSingleton<TmdbImages>();
    }

    private static string? CheckRetryDelay(TimeSpan value) =>
        value >= TimeSpan.Zero && value <= TmdbClient.MaxRetryWait ? null : "it is a time span from 0 to 10 seconds.";
}
