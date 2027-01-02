using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Snugshelf.Cleanup;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Catalogue.Providers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Integrations;
using Snugshelf.Data.Items;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Notices;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Requests;
using Snugshelf.Data.Social;
using Snugshelf.Import;
using Snugshelf.Integrations;
using Snugshelf.Metadata;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Surprise;
using Snugshelf.Scanning;
using Snugshelf.Server.Addons.Api;
using Snugshelf.Server.Addons.FirstPartyData;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Http;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Api;
using Snugshelf.Server.Api.Arr;
using Snugshelf.Server.Api.YouTube;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Avatars;
using Snugshelf.Server.Backup;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Database;
using Snugshelf.Server.DeviceCodes;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Events;
using Snugshelf.Server.Health;
using Snugshelf.Server.Http;
using Snugshelf.Server.Jobs;
using Snugshelf.Server.Keys;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Logging;
using Snugshelf.Server.Monitoring;
using Snugshelf.Server.Playback;
using Snugshelf.Server.Restart;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Timers;
using Snugshelf.Server.Views.Catalogue;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Routes.Items;
using Snugshelf.Server.Views.Routes.Other;
using Snugshelf.Server.Web;
using Snugshelf.Streaming;

namespace Snugshelf.Server;

/// <summary>Verdrahtung des Hosts: Dienste und Pipeline. <c>Program</c> ruft nur das hier und die Startschritte auf.</summary>
public static class SnugshelfHost
{
    public const string ApiPrefix = "/api/v1";
    public const string OpenApiDocument = "v1";

    public static WebApplicationBuilder AddSnugshelf(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;

        // Startschritt 1: Einstellungen aus der fertigen Konfiguration (inkl. Test-Overrides), geprüft vor Schritt 2.
        services.AddSingleton(sp => SettingsLoader.Load(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton(sp =>
        {
            var result = sp.GetRequiredService<SettingsLoadResult>();
            return result.Settings ?? throw new InvalidSettingsException(result.Errors);
        });

        services.AddSnugshelfLogging(builder.Environment);
        services.AddSingleton<TlsCertificateStore>();
        services.AddSingleton<IScheduledTimer, CertificateCheckTimer>();
        services.AddSingleton<IConfigureOptions<KestrelServerOptions>, KestrelSetup>();
        services.AddSingleton<NetworkPolicy>();
        services.AddSnugshelfSecurity();
        services.AddSnugshelfRateLimiting();
        services.AddSnugshelfSpa();
        services.Configure<HostOptions>(o => o.ShutdownTimeout = ShutdownCoordinator.ShutdownTimeout);

        services.AddSingleton<IReadiness, Readiness>();
        services.AddHostedService<ShutdownCoordinator>();
        services.AddSnugshelfHealth();
        services.AddSnugshelfDatabase();

        services.AddSnugshelfKeys();
        services.AddSnugshelfAuth();
        services.AddSnugshelfEvents();
        services.AddSingleton<AdminNoticeService>();
        services.AddSingleton<IAdminNotices>(sp => sp.GetRequiredService<AdminNoticeService>());
        // Startschritt 15 (Timer): Hosted Services starten nach den Startschritten, vor dem Port.
        services.AddHostedService<TimerScheduler>();
        services.AddSnugshelfJobs();
        services.AddSingleton<LibraryService>();
        services.AddSingleton<LibraryTypeListing>();
        services.AddSingleton<LibraryAccessService>();
        services.AddSingleton<AppearanceService>();
        services.AddSingleton<ServerSettingsService>();
        // Sichtbarkeit von Items (VisibleItemsFor, ARCHITECTURE §7/§11), Länder mit Freigabe-Tabelle bis m1-age leer.
        services.AddSingleton<ItemVisibilityCache>();
        services.AddSingleton<IItemVisibilityCache, AvailableTypeVisibility>();
        services.AddSingleton<IRatingCountryCatalog>(NoRatingCountries.Instance);
        // Fachmodule (M1): jedes trägt seine Dienste in seiner eigenen Methode ein, nicht hier.
        // Library types and item kinds (D165, D168), metadata and catalogue providers (D169), request backends and media
        // managers (contract 1.5.0), import and feed sources (contract 1.6.0): frozen right after start step 8a, read on use only.
        services.AddSingleton<LibraryTypeRegistry>();
        services.AddSingleton<ILibraryTypeRegistry>(sp => sp.GetRequiredService<LibraryTypeRegistry>());
        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<IMetadataProviderRegistry>(sp => sp.GetRequiredService<MetadataProviderRegistry>());
        services.AddSingleton<CatalogueProviderRegistry>();
        services.AddSingleton<ICatalogueProviderRegistry>(sp => sp.GetRequiredService<CatalogueProviderRegistry>());
        services.AddSingleton<RequestBackendRegistry>();
        services.AddSingleton<IRequestBackendRegistry>(sp => sp.GetRequiredService<RequestBackendRegistry>());
        services.AddSingleton<MediaManagerRegistry>();
        services.AddSingleton<IMediaManagerRegistry>(sp => sp.GetRequiredService<MediaManagerRegistry>());
        services.AddSingleton<ImportSourceRegistry>();
        services.AddSingleton<IImportSourceRegistry>(sp => sp.GetRequiredService<ImportSourceRegistry>());
        services.AddSingleton<FeedSourceRegistry>();
        services.AddSingleton<IFeedSourceRegistry>(sp => sp.GetRequiredService<FeedSourceRegistry>());
        services.AddSingleton<IItemKinds, RegisteredItemKinds>();
        services.AddSnugshelfScanning();
        services.AddSnugshelfMetadata();
        services.AddSnugshelfIntegrations();
        services.AddExternalServiceChanges();
        services.AddSnugshelfBackup();
        services.AddSnugshelfStreaming();
        services.AddSnugshelfImport();
        services.AddSnugshelfCleanup();
        services.AddSnugshelfDevices();
        services.AddSnugshelfDeviceCodes();
        services.AddSingleton<Data.Export.IUserExportPart, Data.Export.ApiKeyExportPart>();
        services.AddSnugshelfRequestData();
        services.AddSnugshelfNotifications();
        services.AddSnugshelfSocial();
        services.AddSnugshelfAvatars();
        services.AddSnugshelfCollections();
        services.AddSnugshelfSurprise();
        // Wiedergabe im Host (M3 Welle 0b): Fortschrittspuffer (Timer und Shutdown-Schritt 20), Timer session-timeout, Medien-Filter.
        services.AddSingleton<PlaybackWriteBuffer>();
        services.AddSingleton<IPlaybackWriteBuffer>(sp => sp.GetRequiredService<PlaybackWriteBuffer>());
        services.AddSingleton<IScheduledTimer>(sp => sp.GetRequiredService<PlaybackWriteBuffer>());
        services.AddSingleton<IShutdownStep>(sp => sp.GetRequiredService<PlaybackWriteBuffer>());
        services.AddSingleton<IScheduledTimer, SessionTimeoutTimer>();
        services.AddSingleton<MediaSessionFilter>();

        // Addons (M8): loader in start step 8a, registries and the core's adapters (ADDONS.md 3, 4).
        services.AddSnugshelfAddons();
        services.AddYouTubeDataCopy();
        services.AddPlexDataCopy();
        services.AddSingleton<IYouTubeOldRowsCheck, YouTubeOldRowsCheck>();
        services.AddSingleton<ILegacyEndpoints, YouTubeLegacyEndpoints>();
        services.AddSingleton<ILegacyEndpoints, ArrLegacyEndpoints>();
        services.AddSnugshelfAddonAdmin();
        services.AddSnugshelfRestart();

        services.AddSnugshelfMonitoring();
        services.AddSnugshelfLocalization();
        services.AddSnugshelfClientCatalogues();
        services.AddSnugshelfModelEnrichment(OpenApiDocument);
        services.AddSingleton<HomeHubReader>();
        services.AddSingleton<RecommendationReader>();
        services.AddSingleton<SearchReader>();
        services.AddSnugshelfViewEngine(OpenApiDocument);
        Views.Routes.Browse.BrowseViewServices.AddBrowseViews(services);
        services.AddSnugshelfItemViews();
        services.AddOtherViews();
        services.AddSingleton<ISystemInfo, SystemInfo>();
        services.AddSingleton<IThirdPartyLicenses>(_ => new ThirdPartyLicenses(AppContext.BaseDirectory));
        // Enums als camelCase-Text, in der API wie im Event-Stream.
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ProblemCodes.Apply);
        services.AddOpenApi(OpenApiDocument, o => o.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "Snugshelf API",
                Version = OpenApiDocument,
                License = new OpenApiLicense { Name = SystemInfo.License, Identifier = SystemInfo.License },
            };
            // Kein Server-Eintrag: Die Adresse hängt vom Betreiber ab (Reverse Proxy, Http:BaseUrl).
            document.Servers = [];
            return Task.CompletedTask;
        }).DocumentItemKind().DocumentCatalogueId());

        return builder;
    }

    public static WebApplication UseSnugshelf(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        // Zuerst die Client-Adresse (§11), alles danach sieht die echte: Log, Limits, Admin-Netze, HSTS.
        app.UseSnugshelfForwardedHeaders();
        app.UseSnugshelfTrafficCounting();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseSnugshelfRequestLogging();
        app.UseSnugshelfSecurityHeaders();

        // Http:BaseUrl (§8): Ein Proxy darf den Präfix weiterreichen oder abschneiden, beides kommt hier an.
        // Danach erst das Routing, sonst liefe es auf dem Pfad samt Präfix.
        var baseUrl = app.Services.GetRequiredService<SettingsLoadResult>().Settings?.Http.BaseUrl;
        if (!string.IsNullOrEmpty(baseUrl))
            app.UsePathBase(baseUrl);
        app.UseSnugshelfStaticFiles();
        app.UseRouting();
        app.UseSnugshelfCors();
        app.UseAuthentication();
        // Nach der Anmeldung: die Policies zählen je User, sonst je IP.
        app.UseSnugshelfRateLimiting();
        app.UseAuthorization();

        // Health immer ohne Http:BaseUrl (§9).
        app.MapSnugshelfHealth();

        var api = app.MapGroup(ApiPrefix).RequireRateLimiting(RateLimitPolicies.Api);
        api.AddModelEnrichment();
        api.MapSystemEndpoints();
        api.MapAppearanceEndpoints();
        api.MapServerSettingsEndpoints();
        api.MapServerContactEndpoints();
        api.MapAuthEndpoints();
        api.MapDeviceCodeEndpoints();
        api.MapEventStreamEndpoints();
        api.MapAdminNoticeEndpoints();
        api.MapUserEndpoints();
        api.MapApiKeyEndpoints();
        api.MapDeviceEndpoints();
        api.MapAdminKeyEndpoints();
        api.MapRestartEndpoints();
        api.MapAddonAdminEndpoints();
        api.MapJobEndpoints();
        api.MapLibraryEndpoints();
        api.MapLibraryAccessEndpoints();
        api.MapLibraryRatingEndpoints();
        // Andockstellen der Welle-1-Pläne (M1), jede in eigener Datei.
        api.MapLibraryScanEndpoints();
        api.MapLibraryDeleteEndpoints();
        api.MapItemEndpoints();
        api.MapAddonWebhook();
        // Andockstellen der M2-Pläne (Welle 0b), jede in eigener Datei.
        api.MapHomeEndpoints();
        api.MapItemStateEndpoints();
        api.MapSearchEndpoints();
        api.MapPersonEndpoints();
        api.MapSimilarEndpoints();
        api.MapDiscoverEndpoints();
        api.MapRequestEndpoints();
        api.MapPlaylistEndpoints();
        // Andockstellen der M3-Pläne (Welle 0b, D81), jede in eigener Datei.
        api.MapPlaybackEndpoints();
        api.MapMediaFileEndpoints();
        api.MapStreamEndpoints();
        api.MapSessionEndpoints();
        api.MapProgressEndpoints();
        api.MapTranscodingEndpoints();
        api.MapActivityEndpoints();
        api.MapResourceEndpoints();
        api.MapHistoryEndpoints();
        // Andockstellen der M3.5-Pläne (Welle 0), jede in eigener Datei.
        api.MapImportSourceEndpoints();
        api.MapImportRunEndpoints();
        api.MapImportMatchEndpoints();
        api.MapUserExportEndpoints();
        api.MapLibraryHistoryEndpoints();
        // Andockstellen der M4-Pläne (Welle 0b), jede in eigener Datei.
        api.MapCleanupRuleEndpoints();
        api.MapCleanupRunEndpoints();
        api.MapCleanupCandidateEndpoints();
        api.MapKeepEndpoints();
        api.MapTrashEndpoints();
        // Attach points of the M6 Live TV plans (wave 0), each in its own file.
        api.MapChannelEndpoints();
        api.MapChannelPlayEndpoints();
        api.MapGuideEndpoints();
        api.MapFillerPresetEndpoints();
        api.MapClipEndpoints();
        api.MapLiveStreamEndpoints();
        api.MapIptvEndpoints();
        api.MapReviewEndpoints();
        api.MapRecommendationEndpoints();
        api.MapUserBlockEndpoints();
        api.MapNotificationEndpoints();
        api.MapAvatarEndpoints();
        api.MapCollectionEndpoints();
        // Operations of the core API a first-party addon answers (contract 1.8.0).
        api.MapLegacyEndpoints();
        api.MapFeedEndpoints();
        api.MapSurpriseEndpoints();
        api.MapAdminContentEndpoints();
        api.MapSelfImportEndpoints();
        api.MapClientCatalogueEndpoints();
        api.MapViewEndpoints();
        // Addon endpoints below /api/v1/addons/<id>/, present once the registries are sealed (start step 15).
        app.MapSnugshelfAddons();
        app.MapOpenApi(ApiPrefix + "/openapi.json").AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Api);
        app.MapSnugshelfSpa();

        return app;
    }

    /// <summary>
    /// The component <c>ItemKind</c> as an open string (D168 (6)): library types of addons register kinds, so no list is
    /// fixed; the generator alone emits an empty schema for the value type. Built without the registry, which the export
    /// never freezes.
    /// </summary>
    private static OpenApiOptions DocumentItemKind(this OpenApiOptions options)
    {
        var defaultReferenceId = options.CreateSchemaReferenceId;
        options.CreateSchemaReferenceId = info => IsItemKind(info.Type) ? nameof(ItemKind) : defaultReferenceId(info);
        options.AddSchemaTransformer((schema, context, _) =>
        {
            if (!IsItemKind(context.JsonTypeInfo.Type))
                return Task.CompletedTask;
            schema.Type = JsonSchemaType.String;
            schema.Format = null;
            schema.Pattern = null;
            schema.Enum = null;
            schema.Properties?.Clear();
            schema.Required?.Clear();
            schema.Description = ItemKindDescription;
            return Task.CompletedTask;
        });
        return options;
    }

    private const string ItemKindDescription =
        "An item kind registered by a library type. The first-party kinds are movie, show, season, episode and clip; addon "
        + "library types register more (GET /library-types lists them with their roles), so clients must accept unknown kinds.";

    private static bool IsItemKind(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(ItemKind);

    /// <summary>
    /// The component <c>CatalogueId</c> as one string <c>provider:key</c> with its pattern (D166); the generator alone emits an
    /// object with <c>provider</c> and <c>key</c> for the value type although its converter writes a string.
    /// </summary>
    private static OpenApiOptions DocumentCatalogueId(this OpenApiOptions options)
    {
        var defaultReferenceId = options.CreateSchemaReferenceId;
        options.CreateSchemaReferenceId = info => IsCatalogueId(info.Type) ? nameof(CatalogueId) : defaultReferenceId(info);
        options.AddSchemaTransformer((schema, context, _) =>
        {
            if (!IsCatalogueId(context.JsonTypeInfo.Type))
                return Task.CompletedTask;
            schema.Type = JsonSchemaType.String;
            schema.Format = null;
            schema.Enum = null;
            schema.Properties?.Clear();
            schema.Required?.Clear();
            schema.Pattern = CatalogueId.Pattern;
            schema.Examples = [JsonValue.Create("tmdb:603")];
            schema.Description = "A catalogue title: <provider>:<key>, the provider id (lower case) and its key.";
            return Task.CompletedTask;
        });
        return options;
    }

    private static bool IsCatalogueId(Type type) => (Nullable.GetUnderlyingType(type) ?? type) == typeof(CatalogueId);
}
