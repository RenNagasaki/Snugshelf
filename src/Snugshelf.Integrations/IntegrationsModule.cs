using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Requests;
using Snugshelf.Integrations.Sync;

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
        services.AddSnugshelfRequestSending();
        services.AddSnugshelfLibrarySync();
        return services;
    }

    /// <summary>
    /// Requests (D146): the request service, sender, queue downloads and the timer <c>request-sync</c>.
    /// </summary>
    private static IServiceCollection AddSnugshelfRequestSending(this IServiceCollection services)
    {
        services.AddSingleton<RequestViews>();
        services.AddSingleton<IRequestLockProbe, NoRequestLockProbe>();
        services.AddSingleton<IRequestService, RequestService>();
        services.AddOptions<RequestSyncOptions>();
        services.AddSingleton<IArrRequestSender, ArrRequestSender>();
        services.AddSingleton<RequestDownloadStore>();
        services.AddSingleton<IRequestDownloads>(sp => sp.GetRequiredService<RequestDownloadStore>());
        services.AddSingleton<RequestSync>();
        services.AddSingleton<RequestSyncService>();
        services.AddSingleton<IRequestSync>(sp => sp.GetRequiredService<RequestSyncService>());
        services.AddHostedService(sp => sp.GetRequiredService<RequestSyncService>());
        return services;
    }

    /// <summary>The library sync (D148): the timer <c>arr-library-sync</c> and the participant for instance changes.</summary>
    private static IServiceCollection AddSnugshelfLibrarySync(this IServiceCollection services)
    {
        services.AddOptions<ArrLibrarySyncOptions>();
        services.AddSingleton<ArrLibrarySync>();
        services.AddSingleton<ArrLibrarySyncService>();
        services.AddSingleton<IArrLibrarySync>(sp => sp.GetRequiredService<ArrLibrarySyncService>());
        services.AddHostedService(sp => sp.GetRequiredService<ArrLibrarySyncService>());
        services.AddExternalServiceChangeParticipant<ArrLibraryInstanceChangeParticipant>();
        return services;
    }
}
