using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Requests;
using Snugshelf.Core.Security;
using Snugshelf.Data.Home;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Metadata.AgeRatings;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Home;
using Snugshelf.Metadata.Housekeeping;
using Snugshelf.Metadata.Http;
using Snugshelf.Metadata.Images;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Providers;
using Snugshelf.Metadata.Refresh;

namespace Snugshelf.Metadata;

/// <summary>
/// DI des Moduls <c>Metadata</c> (M1 Welle 1, Plan <c>m1-metadata</c>): built-in metadata providers (NFO, TMDB, D169), Bilder-Cache mit SSRF-Schutz,
/// Job <c>metadata-refresh</c> samt Wiederaufnahme, Abonnent von <c>ItemsScanned</c>, Items-API. Dazu die harte Löschung
/// (<see cref="ItemPurgeServices"/> aus <c>Data/Items</c>), weil der Host nur die Modul-Methoden aufruft. Der Host ruft das schon auf.
/// </summary>
public static class MetadataModule
{
    public static IServiceCollection AddSnugshelfMetadata(this IServiceCollection services)
    {
        services.AddSnugshelfItemPurge();

        // Altersfreigabe (Plan m1-age): Tabellen überschreiben die leere Länderliste des Hosts, Item-Teil des Sichtbarkeits-Caches.
        services.AddSingleton<AgeRatingTables>();
        services.AddSingleton<IRatingCountryCatalog>(sp => sp.GetRequiredService<AgeRatingTables>());
        services.TryAddSingleton<ItemVisibilityIndex>();
        services.AddSingleton<ImageStore>();
        services.AddSingleton<IImageFiles>(sp => sp.GetRequiredService<ImageStore>());
        services.AddSingleton<ImageService>();
        services.AddSingleton<ProviderImageSources>();
        services.AddSingleton<IProviderImageUrls, ProviderImageUrls>();
        services.AddSingleton<CandidatePosters>();
        services.AddSingleton<ProviderImageService>();
        services.AddSingleton<PersonPhotoFiles>();
        services.AddSingleton<People.PersonPhotoService>();
        services.AddSingleton<IHousekeepingStep, OrphanMetadataStep>();
        services.AddSingleton<IHousekeepingStep, ThemeCacheStep>();
        services.AddSingleton<IHousekeepingStep, PersonPhotoStep>();
        services.AddSingleton<SafeDownloader>();
        services.AddMetadataProviderServices();
        services.AddCatalogueProviderServices();
        services.AddSingleton<MetadataRefresher>();
        services.AddSingleton<IJobHandler, MetadataRefreshJobHandler>();
        services.AddSingleton<IModuleJobRecovery, MetadataRefreshRecovery>();
        services.AddHostedService<ItemsScannedSubscriber>();
        services.AddSingleton<MetadataSettingsValidator>();
        services.AddSingleton<ISettingsValidator>(sp => sp.GetRequiredService<MetadataSettingsValidator>());
        services.AddSingleton<Core.Metadata.Providers.ICoreSettingsImpact, CoreSettingsImpactRules>();
        services.AddSingleton<ItemService>();
        services.AddSingleton<Playlists.PlaylistService>();
        services.AddSingleton<People.PersonService>();
        services.AddSingleton<Discover.DiscoverService>();
        services.AddSingleton<IDiscoverTitles, Discover.DiscoverTitles>();
        services.AddSingleton<IRequestAvailabilityCheck, Discover.RequestAvailabilityCheck>();
        services.AddSingleton<IWatchlistWriter>(sp => sp.GetRequiredService<Discover.DiscoverService>());
        services.AddSingleton<IDiscoverPosterUrls, Discover.DiscoverPosterUrls>();
        services.AddHostedService<Discover.WatchlistWishSubscriber>();
        services.AddSingleton<Themes.ThemeFiles>();
        services.AddSingleton<Themes.ThemeService>();
        services.AddSingleton<IHomeHub, RecentlyAddedHub>();
        services.AddSingleton<IFeaturedCandidateLoader, FeaturedCandidateLoader>();
        services.AddSingleton<IFeaturedCandidateCache, FeaturedCandidateCache>();
        services.AddSingleton<IHomeHub, FeaturedHub>();
        services.AddSingleton<IHomeHub, WatchlistHub>();
        services.AddSingleton<IHomeSeedSource, RandomHomeSeedSource>();
        services.AddSingleton<Discover.SharedProviderCalls>();
        services.AddSingleton<Discover.ITitleDetailsCache, Discover.TitleDetailsCache>();
        services.AddSingleton<ItemExtrasService>();
        services.AddSingleton<Similar.SimilarItemsService>();

        // Signierte Bild-URLs (D17, T13). Sessions gibt es erst mit M3, bis dahin ist jede Session unbekannt.
        services.TryAddSingleton<IMediaUrlSigner>(sp => new MediaUrlSigner(
            sp.GetRequiredService<ISigningKeys>(),
            sp.GetService<ISessionLiveness>() ?? NoSessions.Instance,
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<Themes.ThemeFilesChangedHandler>();

        services.AddSingleton<Notifications.RequestAvailableNotifier>();
        services.AddSingleton<Notifications.EpisodeOnShelfNotifier>();
        services.AddHostedService<Notifications.NotificationSubscriber>();
        services.AddSingleton<IJobHandler, Notifications.EpisodeAirCheckJob>();
        services.AddHostedService<Notifications.EpisodeAirCheckScheduler>();
        services.AddSingleton<AdminContentService>();
        services.AddSingleton<IHomeHub, UnwatchedHub>();
        services.AddHttpClient(Anime.AniListClient.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddHttpClient(Anime.AnimeMappingJob.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(5));
        services.AddSingleton<Anime.AniListClient>();
        services.AddSingleton<Anime.AnimeMappingStore>();
        services.AddSingleton<Anime.AnimeSeasonService>();
        services.AddSingleton<IJobHandler, Anime.AnimeMappingJob>();
        services.AddHostedService<Anime.AnimeMappingScheduler>();
        return services;
    }

    private sealed class NoSessions : ISessionLiveness
    {
        public static NoSessions Instance { get; } = new();

        public ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken) => ValueTask.FromResult(SessionLiveness.Unknown);
    }
}
