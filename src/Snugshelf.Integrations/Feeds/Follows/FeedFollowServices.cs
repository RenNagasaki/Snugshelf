using Microsoft.Extensions.DependencyInjection;

namespace Snugshelf.Integrations.Feeds.Follows;

/// <summary>DI of the feed follows, entries, states and play targets (decision 14, API part).</summary>
internal static class FeedFollowServices
{
    public static IServiceCollection AddFeedFollows(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IFeedFollowService, FeedFollowService>();
        return services;
    }
}
