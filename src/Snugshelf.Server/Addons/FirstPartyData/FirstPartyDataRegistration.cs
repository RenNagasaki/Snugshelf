using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.YouTube;

namespace Snugshelf.Server.Addons.FirstPartyData;

public static class FirstPartyDataRegistration
{
    /// <summary>The data copy of <c>snugshelf.youtube</c>, the check of the old rows and its housekeeping step.</summary>
    public static IServiceCollection AddYouTubeDataCopy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFirstPartyDataCopy, YouTubeDataCopy>();
        services.AddSingleton<YouTubeOldRows>();
        services.AddSingleton<IHousekeepingStep, YouTubeOldRowsStep>();
        return services;
    }

    /// <summary>The data copy of <c>snugshelf.plex</c>.</summary>
    public static IServiceCollection AddPlexDataCopy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFirstPartyDataCopy, PlexDataCopy>();
        return services;
    }
}
