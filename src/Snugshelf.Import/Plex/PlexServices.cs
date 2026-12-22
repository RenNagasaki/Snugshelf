using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Import.Registries;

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
        services.AddSingleton(PlexRetryPolicy.Default);
        services.AddSingleton<PlexGuidCache>();
        services.AddSingleton<PlexClientIdentity>();
        services.AddSingleton<PlexWatchlistSource>();
        services.AddSingleton<PlexAccountProfiles>();
        services.AddSingleton<PlexSelfImportSource>();
        services.AddSingleton<IBuiltInImportSource, PlexImportSource>();
        return services;
    }
}

/// <summary>
/// The built-in import source <c>plex</c> of the addon <see cref="AddonId"/> (decision 18 of plan
/// <c>m8-ext-import-feeds</c>): the history source with watchlists, account profiles and self-import.
/// </summary>
public sealed class PlexImportSource(
    PlexSource source,
    PlexWatchlistSource watchlists,
    PlexAccountProfiles accountProfiles,
    PlexSelfImportSource selfImport) : IBuiltInImportSource
{
    public const string AddonId = "snugshelf.plex";

    string IBuiltInImportSource.AddonId => AddonId;

    public string Type => PlexSource.Type;

    public IImportSource Source => source;

    public IImportWatchlists? Watchlists => watchlists;

    public IImportAccountProfiles? AccountProfiles => accountProfiles;

    public IImportSelfImport? SelfImport => selfImport;
}
