using Microsoft.AspNetCore.OpenApi;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.Server.Views.Engine;

public static class ViewEngineServices
{
    /// <summary>The view engine, its route table with the item, library and root routes, the URL guard and the OpenAPI of the document model.</summary>
    public static IServiceCollection AddSnugshelfViewEngine(this IServiceCollection services, string openApiDocument)
    {
        services.AddSingleton<ViewRouteTable>();
        services.AddSingleton<ViewPipeline>();
        services.AddSingleton<ViewUrlGuard>();
        services.AddSingleton<ApiOperationIndex>();
        services.AddSingleton<ViewModels>();
        services.AddSingleton<ViewFeatures>();
        services.AddSingleton<DefaultItemViewBuilder>();
        services.AddSingleton<DefaultLibraryViewBuilder>();
        services.AddSingleton<IViewRoute, ItemViewRoute>();
        services.AddSingleton<IViewRoute, LibraryViewRoute>();
        services.AddSingleton<IViewRoute, LibrarySubViewRoute>();
        services.AddSingleton<IViewRoute, RootViewRoute>();
        services.Configure<OpenApiOptions>(openApiDocument, ViewSchemaTransformer.Configure);
        return services;
    }
}
