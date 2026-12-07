using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;
using Snugshelf.Integrations.Arr;

namespace Snugshelf.Integrations;

/// <summary>
/// DI des Moduls <c>Integrations</c> (M1 Welle 1, Plan <c>m1-arr</c>): *arr-Instanzen, API-Client, <see cref="IPathMapper"/>,
/// <see cref="IArrDateAdded"/> und die Entprellung der Webhook-Teil-Scans. Die Endpunkte liegen in <c>Server/Api/ArrEndpoints</c>.
/// </summary>
public static class IntegrationsModule
{
    public static IServiceCollection AddSnugshelfIntegrations(this IServiceCollection services)
    {
        services.AddOptions<ArrWebhookOptions>();
        services.AddHttpClient(ArrApi.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(100));
        services.AddSingleton<IPathMapper, ArrPathMapper>();
        services.AddSingleton<ArrSecrets>();
        services.AddSingleton<ArrApi>();
        services.AddSingleton<ArrInstanceConnections>();
        services.AddSingleton<ArrLibraryFolders>();
        services.AddSingleton<ArrEntryLoader>();
        services.AddSingleton<IArrOwnership, ArrOwnershipService>();
        services.AddSingleton<ArrInstanceService>();
        services.AddSingleton<IArrDateAdded, ArrDateAdded>();
        services.AddSingleton<IArrClient, ArrClient>();
        services.AddSingleton<ArrScanDebouncer>();
        services.AddHostedService(sp => sp.GetRequiredService<ArrScanDebouncer>());
        services.AddSingleton<ArrWebhookReceiver>();
        return services;
    }
}
