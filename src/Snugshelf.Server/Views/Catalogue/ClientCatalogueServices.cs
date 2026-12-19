using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>Client catalogue registration, the per-request header context, served view formats and the housekeeping step.</summary>
public static class ClientCatalogueServices
{
    public static IServiceCollection AddSnugshelfClientCatalogues(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<IViewFormats>(new ViewFormats());
        services.AddSingleton<ClientCatalogueStore>();
        services.AddScoped<IClientCatalogueContext, ClientCatalogueContext>();
        services.AddSingleton<IHousekeepingStep, ClientCatalogueHousekeepingStep>();
        return services;
    }
}
