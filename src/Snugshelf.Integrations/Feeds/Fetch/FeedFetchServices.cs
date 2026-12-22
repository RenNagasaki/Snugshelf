using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Jobs;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>DI of the feed fetch job, its timer, the <c>feed-entry</c> notifications and the feed retention (decisions 8, 15).</summary>
internal static class FeedFetchServices
{
    public static IServiceCollection AddFeedFetch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<FeedFetchJob>();
        services.AddSingleton<IJobHandler>(sp => sp.GetRequiredService<FeedFetchJob>());
        services.AddSingleton<FeedFetchScheduler>();
        services.AddHostedService<FeedFetchTicker>();
        services.AddSingleton<IHousekeepingStep, FeedRetentionStep>();
        services.AddSingleton<INotificationDetailSource, FeedEntryDetails>();
        return services;
    }
}
