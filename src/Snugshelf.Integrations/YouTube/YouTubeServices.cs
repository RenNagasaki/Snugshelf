using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Users;

namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// Registration of the YouTube library (D155 (i), D164): library type, HTTP client, quota gate, OAuth client settings,
/// account link, live data caches, library service, feed job with scheduler and ticker, retention steps, notification
/// details and the revoke on user deletion.
/// </summary>
public static class YouTubeServices
{
    public static IServiceCollection AddSnugshelfYouTube(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryType, YouTubeType>();
        services.AddHttpClient(YouTubeApi.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<YouTubeQuota>();
        services.AddSingleton<YouTubeApi>();
        services.AddSingleton<YouTubeSettingsService>();
        services.AddSingleton<YouTubeFeedScheduler>();
        services.AddSingleton<YouTubeAccountService>();
        services.AddSingleton<YouTubeLiveData>();
        services.AddSingleton<YouTubeLibraryService>();
        services.AddSingleton<YouTubeFeedsJob>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<YouTubeFeedsJob>());
        services.AddHostedService<YouTubeFeedTicker>();
        services.AddSingleton<IHousekeepingStep, YouTubeRetentionStep>();
        services.AddSingleton<IHousekeepingStep, YouTubeNotificationRetentionStep>();
        services.AddSingleton<INotificationDetailSource, YouTubeVideoDetails>();
        services.AddSingleton<YouTubeUserDeletionStep>();
        services.AddSingleton<IUserDeletionStep>(sp => sp.GetRequiredService<YouTubeUserDeletionStep>());
        return services;
    }
}
