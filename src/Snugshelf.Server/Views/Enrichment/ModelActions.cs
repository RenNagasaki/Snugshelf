using System.Text.Json.Nodes;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// The per-entry action names of <c>view.actions</c> (letters and digits only, VIEWS.md 4.3 path rules) and, per enriched
/// model, the public operation and method each name calls. A name appears on an entry only when the caller may perform
/// it at that moment, by the rules the operation enforces.
/// </summary>
public static class ModelActions
{
    public const string Cancel = "cancel";
    public const string Report = "report";
    public const string BlockAuthor = "blockAuthor";
    public const string Dismiss = "dismiss";
    public const string BlockSender = "blockSender";
    public const string MarkRead = "markRead";
    public const string Delete = "delete";
    public const string Remove = "remove";
    public const string MoveUp = "moveUp";
    public const string MoveDown = "moveDown";
    public const string Unkeep = "unkeep";
    public const string RemoveFromCollection = "removeFromCollection";
    public const string Watched = "watched";
    public const string Unwatched = "unwatched";
    public const string Revoke = "revoke";
    public const string Unblock = "unblock";
    public const string BellOn = "bellOn";
    public const string BellOff = "bellOff";

    /// <summary>Model -> action name -> (operation id, HTTP method).</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, (string Operation, string Method)>> ByModel =
        new Dictionary<string, IReadOnlyDictionary<string, (string, string)>>(StringComparer.Ordinal)
        {
            [EnrichedModels.RequestView] = Map((Cancel, "cancelRequest", "DELETE")),
            [EnrichedModels.ItemReviewView] = Map((Report, "reportItemReview", "POST"), (BlockAuthor, "blockUser", "PUT")),
            [EnrichedModels.RecommendationView] = Map(
                (Dismiss, "dismissRecommendation", "POST"), (Report, "reportRecommendation", "POST"), (BlockSender, "blockUser", "PUT")),
            [EnrichedModels.NotificationView] = Map((MarkRead, "markNotificationRead", "POST"), (Delete, "deleteNotification", "DELETE")),
            [EnrichedModels.PlaylistEntryView] = Map(
                (Remove, "removePlaylistEntry", "DELETE"), (MoveUp, "reorderPlaylist", "PUT"), (MoveDown, "reorderPlaylist", "PUT")),
            [EnrichedModels.KeepMarkView] = Map((Unkeep, "unkeepItem", "DELETE")),
            [EnrichedModels.ItemCard] = Map((RemoveFromCollection, "changeCollectionItems", "PUT")),
            [EnrichedModels.YouTubeVideoView] = Map((Watched, "setYouTubeVideoState", "PUT"), (Unwatched, "setYouTubeVideoState", "PUT")),
            [EnrichedModels.YouTubeSubscriptionView] = Map((BellOn, "setYouTubeChannelBell", "PUT"), (BellOff, "setYouTubeChannelBell", "PUT")),
            [EnrichedModels.DeviceView] = Map((Revoke, "revokeOwnDevice", "DELETE")),
            [EnrichedModels.ApiKeyView] = Map((Delete, "deleteApiKey", "DELETE")),
            [EnrichedModels.BlockedUserView] = Map((Unblock, "unblockUser", "DELETE")),
            [EnrichedModels.ChannelSummary] = Map((Delete, "deleteChannel", "DELETE")),
            [EnrichedModels.FeedEntryView] = Map((Watched, "setFeedEntryState", "PUT"), (Unwatched, "setFeedEntryState", "PUT")),
        };

    private static IReadOnlyDictionary<string, (string, string)> Map(params (string Name, string Operation, string Method)[] actions) =>
        actions.ToDictionary(a => a.Name, a => (a.Operation, a.Method), StringComparer.Ordinal);
}

/// <summary>The actions of one entry; empty means <c>view.actions</c> is left out.</summary>
public sealed class ActionSet
{
    private readonly Dictionary<string, ModelAction> _actions = new(StringComparer.Ordinal);

    /// <summary>Adds <paramref name="name"/> with the URL of <paramref name="path"/> below <c>/api/v1/</c> when <paramref name="allowed"/>.</summary>
    public ActionSet Add(bool allowed, string name, string path, JsonObject? body = null)
    {
        if (allowed)
            _actions[name] = new ModelAction(SourceLink.Api(path), body);
        return this;
    }

    public IReadOnlyDictionary<string, ModelAction>? ToMap() => _actions.Count == 0 ? null : _actions;
}
