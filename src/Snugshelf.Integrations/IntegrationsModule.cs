using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Arr;
using Snugshelf.Integrations.Feeds.Fetch;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.Integrations.Requests;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations;

/// <summary>
/// DI of the module <c>Integrations</c>: *arr instances and API client, <see cref="IPathMapper"/>, <see cref="IArrDateAdded"/>,
/// the built-in request backend and media manager, request and holdings sync, the *arr webhook and the feed flow
/// (contract 1.6.0; the guarded feed sources <c>Feeds/Registries/IFeedSources</c> come from the addon host). The endpoints live in
/// <c>Server/Api/ArrEndpoints</c>; the webhook reports through <c>IServiceEventsFactory</c> and the partial scan debouncer,
/// both registered by the addon host (decision 9).
/// </summary>
public static class IntegrationsModule
{
    public static IServiceCollection AddSnugshelfIntegrations(this IServiceCollection services)
    {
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
        services.AddSingleton<ArrWebhookReceiver>();
        services.AddSnugshelfRequestSending();
        services.AddSnugshelfLibrarySync();
        services.AddFeedFollows();
        services.AddFeedFetch();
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
        services.AddRequestBackendStates();
        services.AddHeldTitles();
        services.AddOptions<RequestSyncOptions>();
        services.AddArrRequestBackend();
        services.AddArrMediaManager();
        services.AddSingleton<RequestDownloadStore>();
        services.AddSingleton<IRequestDownloads>(sp => sp.GetRequiredService<RequestDownloadStore>());
        services.AddSingleton<RequestSync>();
        services.AddSingleton<RequestSyncService>();
        services.AddSingleton<IRequestSync>(sp => sp.GetRequiredService<RequestSyncService>());
        services.AddHostedService(sp => sp.GetRequiredService<RequestSyncService>());
        return services;
    }

    /// <summary>The holdings sync (D148, decision 7): the timer <c>arr-library-sync</c> and the participant for service changes.</summary>
    private static IServiceCollection AddSnugshelfLibrarySync(this IServiceCollection services)
    {
        services.AddOptions<ArrLibrarySyncOptions>();
        services.AddSingleton<HoldingsSync>();
        services.AddSingleton<HoldingsSyncService>();
        services.AddSingleton<IHoldingsSync>(sp => sp.GetRequiredService<HoldingsSyncService>());
        services.AddHostedService(sp => sp.GetRequiredService<HoldingsSyncService>());
        services.AddExternalServiceChangeParticipant<HoldingsChangeParticipant>();
        return services;
    }
}
