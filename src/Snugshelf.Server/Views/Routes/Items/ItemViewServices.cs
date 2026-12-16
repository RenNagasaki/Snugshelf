using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Kinds.Video;

namespace Snugshelf.Server.Views.Routes.Items;

public static class ItemViewServices
{
    /// <summary>The item, person, playlist and own list views (plan M8 T10) and the video item builders.</summary>
    public static IServiceCollection AddSnugshelfItemViews(this IServiceCollection services)
    {
        services.AddVideoItemViews();
        services.AddSingleton<SocialSections>();
        services.AddSingleton<ItemGridSections>();
        services.AddSingleton<IViewRoute, RecommendSheetRoute>();
        services.AddSingleton<IViewRoute, ReviewSheetRoute>();
        services.AddSingleton<IViewRoute, PersonViewRoute>();
        services.AddSingleton<IViewRoute, PlaylistsViewRoute>();
        services.AddSingleton<IViewRoute, PlaylistViewRoute>();
        services.AddSingleton<IViewRoute, WatchlistViewRoute>();
        services.AddSingleton<IViewRoute, FavoritesViewRoute>();
        services.AddSingleton<IViewRoute, KeepsViewRoute>();
        services.AddSingleton<IViewRoute, HistoryViewRoute>();
        services.AddSingleton<IViewRoute, NotificationsViewRoute>();
        return services;
    }
}
