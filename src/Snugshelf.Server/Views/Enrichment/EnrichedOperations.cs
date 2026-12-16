namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// The raw operations that are enriched with a known <c>Snugshelf-Catalogue</c> hash, with the schema of their answer
/// body (an enriched model, a wrapper of <see cref="ModelContainers"/>, or an array of either). Every other operation
/// ignores the header (VIEWS.md 3 and 6.4 as amended by D163).
/// </summary>
public static class EnrichedOperations
{
    public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["getHome"] = "HomeView",
        ["listItems"] = "ItemCardPage",
        ["getItem"] = EnrichedModels.ItemView,
        ["updateItem"] = EnrichedModels.ItemView,
        ["getItemChildren"] = EnrichedModels.ItemCard,
        ["getSurprise"] = EnrichedModels.ItemCard,
        ["getSimilarItems"] = EnrichedModels.ItemCard,
        ["search"] = "SearchResult",
        ["getPerson"] = EnrichedModels.PersonView,
        ["getPersonTitles"] = EnrichedModels.DiscoverEntry,
        ["listLibraryPeople"] = EnrichedModels.PersonHit,
        ["discover"] = "DiscoverView",
        ["discoverTitle"] = EnrichedModels.DiscoverTitleView,
        ["discoverTitleDetails"] = EnrichedModels.DiscoverDetailsView,
        ["listWishes"] = EnrichedModels.DiscoverEntry,
        ["addWish"] = EnrichedModels.DiscoverEntry,
        ["listRequests"] = "RequestPage",
        ["getRequest"] = EnrichedModels.RequestView,
        ["createRequest"] = EnrichedModels.RequestView,
        ["approveRequest"] = EnrichedModels.RequestView,
        ["declineRequest"] = EnrichedModels.RequestView,
        ["retryRequest"] = EnrichedModels.RequestView,
        ["listNotifications"] = "NotificationPage",
        ["listRecommendations"] = EnrichedModels.RecommendationView,
        ["listItemReviews"] = "ItemReviewList",
        ["saveOwnItemReview"] = EnrichedModels.ItemReviewView,
        ["listPlaylists"] = EnrichedModels.PlaylistSummary,
        ["getPlaylist"] = EnrichedModels.PlaylistView,
        ["createPlaylist"] = EnrichedModels.PlaylistView,
        ["renamePlaylist"] = EnrichedModels.PlaylistView,
        ["addPlaylistItems"] = EnrichedModels.PlaylistView,
        ["reorderPlaylist"] = EnrichedModels.PlaylistView,
        ["listLibraryCollections"] = EnrichedModels.CollectionView,
        ["getCollection"] = "CollectionPage",
        ["createCollection"] = EnrichedModels.CollectionView,
        ["updateCollection"] = EnrichedModels.CollectionView,
        ["changeCollectionItems"] = EnrichedModels.CollectionView,
        ["getMyHistory"] = "HistoryPage",
        ["listMyKeeps"] = EnrichedModels.KeepMarkView,
        ["keepItem"] = EnrichedModels.KeepMarkView,
        ["listChannels"] = EnrichedModels.ChannelSummary,
        ["getChannel"] = EnrichedModels.ChannelView,
        ["createChannel"] = EnrichedModels.ChannelView,
        ["updateChannel"] = EnrichedModels.ChannelView,
        ["getChannelNow"] = EnrichedModels.NowView,
        ["getGuide"] = EnrichedModels.GuideChannel,
        ["listYouTubeVideos"] = "YouTubeFeedPage",
        ["getYouTubeVideo"] = EnrichedModels.YouTubeVideoView,
        ["setYouTubeVideoState"] = EnrichedModels.YouTubeVideoView,
        ["listYouTubeChannels"] = EnrichedModels.YouTubeChannelView,
        ["listOwnDevices"] = EnrichedModels.DeviceView,
        ["listApiKeys"] = EnrichedModels.ApiKeyView,
        ["listOwnBlocks"] = EnrichedModels.BlockedUserView,
    };
}
