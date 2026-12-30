using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Paths;
using Snugshelf.Core.Requests;
using Snugshelf.Data.Integrations;
using Snugshelf.Integrations.Feeds.Fetch;
using Snugshelf.Integrations.Feeds.Follows;
using Snugshelf.Integrations.Paths;
using Snugshelf.Integrations.Requests;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations;

/// <summary>
/// DI of the module <c>Integrations</c>: <see cref="IPathMapper"/> (the watch history import maps paths with it), the request
/// workflow, request and holdings sync and the feed flow (contract 1.6.0). Request backends, media managers and feed sources
/// come from addons through the addon host.
/// </summary>
public static class IntegrationsModule
{
    public static IServiceCollection AddSnugshelfIntegrations(this IServiceCollection services)
    {
        services.AddSingleton<IPathMapper, PathMapper>();
        services.AddSnugshelfRequestSending();
        services.AddSnugshelfLibrarySync();
        services.AddFeedFollows();
        services.AddFeedFetch();
        return services;
    }

    /// <summary>
    /// Requests (D146): the request service, queue downloads and the timer <c>request-sync</c>.
    /// </summary>
    private static IServiceCollection AddSnugshelfRequestSending(this IServiceCollection services)
    {
        services.AddSingleton<RequestViews>();
        services.AddSingleton<IRequestLockProbe, NoRequestLockProbe>();
        services.AddSingleton<IRequestService, RequestService>();
        services.AddRequestBackendStates();
        services.AddHeldTitles();
        services.AddOptions<RequestSyncOptions>();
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
