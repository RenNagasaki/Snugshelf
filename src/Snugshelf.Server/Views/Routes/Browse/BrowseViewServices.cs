using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Kinds.Library;

namespace Snugshelf.Server.Views.Routes.Browse;

public static class BrowseViewServices
{
    /// <summary>The browse routes (home, surprise, collections, Discover, requests, search) and the built-in library view of movie and show libraries.</summary>
    public static IServiceCollection AddBrowseViews(this IServiceCollection services)
    {
        services.AddSingleton<HomeSections>();
        services.AddSingleton<DiscoverRows>();
        services.AddSingleton<IViewRoute, HomeViewRoute>();
        services.AddSingleton<IViewRoute, SurpriseViewRoute>();
        services.AddSingleton<IViewRoute, CollectionViewRoute>();
        services.AddSingleton<IViewRoute, DiscoverViewRoute>();
        services.AddSingleton<IViewRoute, DiscoverTitleViewRoute>();
        services.AddSingleton<IViewRoute, RequestSheetViewRoute>();
        services.AddSingleton<IViewRoute, RequestsViewRoute>();
        services.AddSingleton<IViewRoute, SearchViewRoute>();
        services.AddSingleton<ShelfLibraryViewBuilder>();
        services.AddSingleton(new BuiltInLibraryView(ShelfLibraryViewBuilder.Covers, typeof(ShelfLibraryViewBuilder)));
        return services;
    }
}
