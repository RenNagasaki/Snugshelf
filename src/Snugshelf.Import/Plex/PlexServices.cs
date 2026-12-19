using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Plex;

/// <summary>DI der Quelle Plex (Plan <c>m35-plex</c>), gerufen aus <c>ImportModule.AddSnugshelfImport</c>.</summary>
public static class PlexServices
{
    /// <summary>Timeout je Anfrage an Plex oder plex.tv.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(100);

    public static IServiceCollection AddSnugshelfPlexSource(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(PlexSource.HttpClientName, c => c.Timeout = RequestTimeout);
        services.AddSingleton<PlexConnectionCache>();
        services.AddSingleton<PlexSource>();
        services.AddSingleton<IWatchHistorySource>(sp => sp.GetRequiredService<PlexSource>());
        services.AddSingleton(PlexRetryPolicy.Default);
        services.AddSingleton<PlexGuidCache>();
        services.AddSingleton<PlexClientIdentity>();
        services.AddSingleton<Watchlists.IWatchlistSource, PlexWatchlistSource>();
        services.AddSingleton<Watchlists.ISourceAccountProfiles, PlexAccountProfiles>();
        services.AddSingleton<SelfImport.ISelfImportSource, PlexSelfImportSource>();
        return services;
    }
}
