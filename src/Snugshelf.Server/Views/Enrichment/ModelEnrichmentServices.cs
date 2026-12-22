using Microsoft.AspNetCore.OpenApi;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Http;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Enrichment;

public static class ModelEnrichmentServices
{
    /// <summary>Enrichers, the document transform, localized problem details and the OpenAPI of the enrichment.</summary>
    public static IServiceCollection AddSnugshelfModelEnrichment(this IServiceCollection services, string openApiDocument)
    {
        services.AddSingleton<IModelEnricher, ItemCardEnricher>();
        services.AddSingleton<IModelEnricher, ItemViewEnricher>();
        services.AddSingleton<IModelEnricher>(new CreditEnricher(EnrichedModels.ItemCreditView));
        services.AddSingleton<IModelEnricher>(new CreditEnricher(EnrichedModels.DiscoverCreditView));
        services.AddSingleton<IModelEnricher, RequestEnricher>();
        services.AddSingleton<IModelEnricher, DiscoverEntryEnricher>();
        services.AddSingleton<IModelEnricher, DiscoverTitleEnricher>();
        services.AddSingleton<IModelEnricher, DiscoverSeasonEnricher>();
        services.AddSingleton<IModelEnricher, DiscoverDetailsEnricher>();
        services.AddSingleton<IModelEnricher, PersonViewEnricher>();
        services.AddSingleton<IModelEnricher, PersonHitEnricher>();
        services.AddSingleton<IModelEnricher, NotificationEnricher>();
        services.AddSingleton<IModelEnricher, RecommendationEnricher>();
        services.AddSingleton<IModelEnricher, ReviewEnricher>();
        services.AddSingleton<IModelEnricher, PlaylistSummaryEnricher>();
        services.AddSingleton<IModelEnricher, PlaylistViewEnricher>();
        services.AddSingleton<IModelEnricher, PlaylistEntryEnricher>();
        services.AddSingleton<IModelEnricher, CollectionEnricher>();
        services.AddSingleton<IModelEnricher, HistoryEnricher>();
        services.AddSingleton<IModelEnricher, KeepEnricher>();
        services.AddSingleton<IModelEnricher, ChannelSummaryEnricher>();
        services.AddSingleton<IModelEnricher, ChannelViewEnricher>();
        services.AddSingleton<IModelEnricher, NowEnricher>();
        services.AddSingleton<IModelEnricher, GuideChannelEnricher>();
        services.AddSingleton<IModelEnricher>(sp => new ProgramEnricher(
            sp.GetRequiredService<ILabelFormatter>(), sp.GetRequiredService<SettingsLoadResult>().TimeZone ?? TimeZoneInfo.Utc));
        services.AddSingleton<IModelEnricher, YouTubeVideoEnricher>();
        services.AddSingleton<IModelEnricher, YouTubeSubscriptionEnricher>();
        services.AddSingleton<IModelEnricher, YouTubePlaylistEnricher>();
        services.AddSingleton<IModelEnricher, DeviceEnricher>();
        services.AddSingleton<IModelEnricher, ApiKeyEnricher>();
        services.AddSingleton<IModelEnricher, BlockedUserEnricher>();
        services.AddSingleton<IModelEnricher, FeedFollowEnricher>();
        services.AddSingleton<IModelEnricher, FeedEntryEnricher>();
        services.AddSingleton<IModelEnrichment, ModelEnrichment>();
        services.AddHttpContextAccessor();
        services.AddSingleton<ICollectionEditCheck, CollectionEditCheck>();
        services.AddSingleton<IPlaylistOrderLookup, PlaylistOrderLookup>();
        services.AddSingleton<IEnrichmentRequests, EnrichmentRequests>();
        services.AddSingleton<IDocumentDataTransform, DocumentDataTransform>();
        services.AddSnugshelfLocalizedProblemDetails();
        services.Configure<OpenApiOptions>(openApiDocument, EnrichmentOpenApi.Configure);
        return services;
    }
}
