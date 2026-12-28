using Snugshelf.Server.Addons.Http;

namespace Snugshelf.Server.Addons.Legacy;

public static class LegacyServices
{
    /// <summary>The operations of the registered <see cref="ILegacyEndpoints"/>, their dispatcher and the result writer shared with the addon endpoints.</summary>
    public static IServiceCollection AddAddonLegacyOperations(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<LegacyOperations>();
        services.AddSingleton<ILegacyOperations>(sp => sp.GetRequiredService<LegacyOperations>());
        services.AddSingleton<ILegacyDispatcher, LegacyDispatcher>();
        services.AddSingleton<AddonResultWriter>();
        return services;
    }

    /// <summary>Maps every registered <see cref="ILegacyEndpoints"/> into <paramref name="api"/> (the <c>/api/v1</c> group).</summary>
    public static RouteGroupBuilder MapLegacyEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        foreach (var endpoints in ((IEndpointRouteBuilder)api).ServiceProvider.GetServices<ILegacyEndpoints>())
            endpoints.Map(api);
        return api;
    }
}
