using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Integrations.YouTube;

/// <summary>Registration of the YouTube library (D155 (i)): feed and Data API clients, OAuth, feed ticker, retention step.</summary>
public static class YouTubeServices
{
    public static IServiceCollection AddSnugshelfYouTube(this IServiceCollection services)
    {
        services.AddHttpClient(YouTubeApi.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<YouTubeApi>();
        services.AddSingleton<YouTubeSettingsService>();
        services.AddSingleton<YouTubeFeedStore>();
        services.AddSingleton<YouTubeChannelService>();
        services.AddSingleton<YouTubeOAuthService>();
        services.AddSingleton<YouTubeFeedsJob>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<YouTubeFeedsJob>());
        services.AddSingleton<YouTubeFeedTicker>();
        services.AddHostedService(sp => sp.GetRequiredService<YouTubeFeedTicker>());
        services.AddSingleton<IHousekeepingStep, YouTubeRetentionStep>();
        services.AddSingleton<INotificationDetailSource, YouTubeVideoDetails>();
        return services;
    }
}
