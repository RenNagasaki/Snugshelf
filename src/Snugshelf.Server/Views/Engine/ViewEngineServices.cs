using Microsoft.AspNetCore.OpenApi;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Root;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Views.Engine;

public static class ViewEngineServices
{
    /// <summary>
    /// The view engine, its route table with the item, library, addon and root routes, the contribution dispatch, the URL
    /// guard, the built-in view keys the addon loader checks against and the OpenAPI of the document model.
    /// </summary>
    public static IServiceCollection AddSnugshelfViewEngine(this IServiceCollection services, string openApiDocument)
    {
        services.AddSingleton<ViewRouteTable>();
        services.AddSingleton<ViewPipeline>();
        services.AddSingleton<ViewUrlGuard>();
        services.AddSingleton<ApiOperationIndex>();
        services.AddSingleton<ViewModels>();
        services.AddSingleton<ViewFeatures>();
        services.AddSingleton<CatalogueLabels>();
        services.AddSingleton<ViewDispatch>();
        services.AddSingleton<DefaultItemViewBuilder>();
        services.AddSingleton<DefaultLibraryViewBuilder>();
        services.AddSingleton<SettingsSwitcher>();
        services.AddSingleton<ISettingsSwitcher>(sp => sp.GetRequiredService<SettingsSwitcher>());
        services.AddSingleton<IViewDecorator>(sp => sp.GetRequiredService<SettingsSwitcher>());
        services.AddSingleton<IViewRoute, ItemViewRoute>();
        services.AddSingleton<IViewRoute, LibraryViewRoute>();
        services.AddSingleton<IViewRoute, LibrarySubViewRoute>();
        services.AddSingleton<IViewRoute, AddonViewRoute>();
        services.AddSingleton<IViewRoute, RootViewRoute>();
        services.AddSingleton<IBuiltInViewKeys, BuiltInViewKeys>();
        services.AddExceptionHandler<AddonViewFailedExceptionHandler>();
        services.Configure<OpenApiOptions>(openApiDocument, ViewSchemaTransformer.Configure);
        return services;
    }

    /// <summary>A built-in settings tab (D168 (2)): the contributor <typeparamref name="T"/> as a singleton, its registration and its route <c>settings/&lt;key&gt;</c>.</summary>
    public static IServiceCollection AddBuiltInSettingsTab<T>(this IServiceCollection services, string key)
        where T : RouteViewContributor
    {
        var tab = new BuiltInSettingsTab(key, typeof(T));
        services.AddSingleton<T>();
        services.AddSingleton(tab);
        services.AddSingleton<IViewRoute>(sp => new BuiltInSettingsTabRoute(tab, sp.GetRequiredService<ViewDispatch>()));
        return services;
    }
}

/// <summary>
/// The built-in view keys an addon may not take (D168 (4)): the patterns of every registered view route, the root
/// navigation keys and the built-in settings tab keys; read when the addon loader asks, never in the constructor.
/// </summary>
public sealed class BuiltInViewKeys(IServiceProvider services) : IBuiltInViewKeys
{
    public IReadOnlyList<string> RoutePatterns => [.. services.GetServices<IViewRoute>().Select(r => r.Pattern)];

    public IReadOnlyList<string> NavigationKeys => RootViewRoute.Keys;

    public IReadOnlyList<string> SettingsTabKeys => [.. SettingsTabs.All.Select(t => t.Key)];
}
