using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Integrations.Registries;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Arr;

/// <summary>DI of the built-in *arr request backends: Sonarr, then Radarr, in this registry order.</summary>
public static class ArrRequestBackendServices
{
    /// <summary>Needs the *arr services of <c>AddSnugshelfIntegrations</c> (connections, entry loader, API).</summary>
    public static IServiceCollection AddArrRequestBackend(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<RequestSyncOptions>();
        services.TryAddSingleton<ArrRequestSender>();
        services.AddSingleton<IBuiltInRequestBackend>(sp => ActivatorUtilities.CreateInstance<ArrRequestBackend>(sp, ArrKind.Sonarr));
        services.AddSingleton<IBuiltInRequestBackend>(sp => ActivatorUtilities.CreateInstance<ArrRequestBackend>(sp, ArrKind.Radarr));
        return services;
    }
}
