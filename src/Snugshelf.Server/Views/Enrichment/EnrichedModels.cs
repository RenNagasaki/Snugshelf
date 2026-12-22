using System.Text.Json.Nodes;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Schema names (OpenAPI component ids) of the enriched models: each carries <c>labels</c> and <c>view</c> in documents
/// and in raw answers with a known <c>Snugshelf-Catalogue</c> hash. One <see cref="IModelEnricher"/> per name.
/// </summary>
public static class EnrichedModels
{
    public const string ItemCard = nameof(ItemCard);
    public const string ItemView = nameof(ItemView);
    public const string ItemCreditView = nameof(ItemCreditView);
    public const string RequestView = nameof(RequestView);
    public const string DiscoverEntry = nameof(DiscoverEntry);
    public const string DiscoverTitleView = nameof(DiscoverTitleView);
    public const string DiscoverDetailsView = nameof(DiscoverDetailsView);
    public const string DiscoverSeasonView = nameof(DiscoverSeasonView);
    public const string DiscoverCreditView = nameof(DiscoverCreditView);
    public const string PersonView = nameof(PersonView);
    public const string PersonHit = nameof(PersonHit);
    public const string NotificationView = nameof(NotificationView);
    public const string RecommendationView = nameof(RecommendationView);
    public const string ItemReviewView = nameof(ItemReviewView);
    public const string PlaylistSummary = nameof(PlaylistSummary);
    public const string PlaylistView = nameof(PlaylistView);
    public const string PlaylistEntryView = nameof(PlaylistEntryView);
    public const string CollectionView = nameof(CollectionView);
    public const string HistoryEntry = nameof(HistoryEntry);
    public const string KeepMarkView = nameof(KeepMarkView);
    public const string ChannelSummary = nameof(ChannelSummary);
    public const string ChannelView = nameof(ChannelView);
    public const string NowView = nameof(NowView);
    public const string GuideChannel = nameof(GuideChannel);
    public const string ProgramView = nameof(ProgramView);
    public const string YouTubeVideoView = nameof(YouTubeVideoView);
    public const string YouTubeSubscriptionView = nameof(YouTubeSubscriptionView);
    public const string YouTubePlaylistSummary = nameof(YouTubePlaylistSummary);
    public const string DeviceView = nameof(DeviceView);
    public const string ApiKeyView = nameof(ApiKeyView);
    public const string BlockedUserView = nameof(BlockedUserView);
    public const string FeedFollowView = nameof(FeedFollowView);
    public const string FeedEntryView = nameof(FeedEntryView);

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        ItemCard, ItemView, ItemCreditView, RequestView, DiscoverEntry, DiscoverTitleView, DiscoverDetailsView, DiscoverSeasonView,
        DiscoverCreditView, PersonView, PersonHit, NotificationView, RecommendationView, ItemReviewView, PlaylistSummary,
        PlaylistView, PlaylistEntryView, CollectionView, HistoryEntry, KeepMarkView, ChannelSummary, ChannelView, NowView,
        GuideChannel, ProgramView, YouTubeVideoView, YouTubeSubscriptionView, YouTubePlaylistSummary, DeviceView, ApiKeyView, BlockedUserView,
        FeedFollowView, FeedEntryView,
    };
}

/// <summary>
/// Wrapper schemas that carry enriched models without being one (pages, hubs, search results): enrichment walks into the
/// named properties (an array or a single object) and leaves the wrapper itself unchanged.
/// </summary>
public static class ModelContainers
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Property, string Model)>> All =
        new Dictionary<string, IReadOnlyList<(string, string)>>(StringComparer.Ordinal)
        {
            ["HomeView"] = [("hubs", "HomeHubView")],
            ["HomeHubView"] = [("items", EnrichedModels.ItemCard)],
            ["ItemCardPage"] = [("items", EnrichedModels.ItemCard)],
            ["SearchResult"] = [("items", EnrichedModels.ItemCard), ("episodes", EnrichedModels.ItemCard), ("people", EnrichedModels.PersonHit)],
            ["DiscoverView"] = [("items", EnrichedModels.DiscoverEntry)],
            ["RequestPage"] = [("items", EnrichedModels.RequestView)],
            ["NotificationPage"] = [("items", EnrichedModels.NotificationView)],
            ["ItemReviewList"] = [("items", EnrichedModels.ItemReviewView)],
            ["HistoryPage"] = [("items", EnrichedModels.HistoryEntry)],
            ["CollectionPage"] = [("collection", EnrichedModels.CollectionView), ("items", EnrichedModels.ItemCard)],
            ["YouTubeFeedPage"] = [("items", EnrichedModels.YouTubeVideoView)],
            ["YouTubeSubscriptionPage"] = [("items", EnrichedModels.YouTubeSubscriptionView)],
            ["YouTubeChannelUploads"] = [("items", EnrichedModels.YouTubeVideoView)],
            ["YouTubePlaylistSummaryPage"] = [("items", EnrichedModels.YouTubePlaylistSummary)],
            ["YouTubePlaylistDetail"] = [("items", EnrichedModels.YouTubeVideoView)],
            ["FeedFollowList"] = [("items", EnrichedModels.FeedFollowView)],
            ["FeedEntryPage"] = [("items", EnrichedModels.FeedEntryView)],
        };

    /// <summary>
    /// The request the models inside <paramref name="wrapper"/> are enriched with: a <c>CollectionPage</c> of a manual
    /// collection the caller may edit names it, so its cards offer <c>removeFromCollection</c>.
    /// </summary>
    public static EnrichmentRequest Scope(string model, JsonObject wrapper, EnrichmentRequest request)
    {
        ArgumentNullException.ThrowIfNull(wrapper);
        ArgumentNullException.ThrowIfNull(request);
        if (model != "CollectionPage" || JsonRead.Object(wrapper, "collection") is not { } collection)
            return request;
        return JsonRead.Is(collection, "kind", "manual") && JsonRead.Bool(collection, "canEdit")
            && Guid.TryParse(JsonRead.String(collection, "id"), out var id)
            ? request with { EditableCollectionId = id }
            : request with { EditableCollectionId = null };
    }
}
