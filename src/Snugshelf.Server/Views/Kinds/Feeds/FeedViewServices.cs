using Snugshelf.Server.Views.Engine;

namespace Snugshelf.Server.Views.Kinds.Feeds;

/// <summary>The core feed view (chosen by <c>LibraryViewRouteBase</c> through <see cref="FeedLibraryViewBuilder.For"/>) and the route <c>feed-entry/{entryId}</c>.</summary>
public static class FeedViewServices
{
    public static IServiceCollection AddFeedViews(this IServiceCollection services)
    {
        services.AddSingleton<FeedLibraryViewBuilder>();
        services.AddSingleton<IViewRoute, FeedEntryViewRoute>();
        return services;
    }
}
