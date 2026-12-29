using System.Text.Json.Nodes;
using Snugshelf.Data.YouTube;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// The <c>view</c> object of an enriched model (VIEWS.md 4.4): the route of the entry's own view, the progress 0..1
/// where a playback position exists, the signed image URLs the server chose for the entry, the absolute external web
/// page of the entry (<see cref="WebUrl"/>) and the per-entry <see cref="ModelAction"/>s the caller may perform now
/// (decision of 2026-12-16). Absent values are not written. The
/// record only names the OpenAPI schema <c>ModelView</c>; enrichment writes JSON.
/// </summary>
public sealed record ModelView(string? Route, double? Progress, string? Poster, string? Backdrop, IReadOnlyDictionary<string, ModelAction>? Actions = null)
{
    public const string SchemaName = nameof(ModelView);
    public const string Property = "view";
    public const string LabelsProperty = "labels";
    public const string ActionsProperty = "actions";
    public const string WebUrlProperty = "webUrl";

    /// <summary>The entry's page outside Snugshelf (a YouTube video's watch page), the hand-off target without the engine.</summary>
    public string? WebUrl { get; init; }

    public JsonObject ToJson()
    {
        var view = new JsonObject();
        if (Route is not null)
            view["route"] = Route;
        if (Progress is { } progress)
            view["progress"] = Math.Round(Math.Clamp(progress, 0, 1), 3);
        if (Poster is not null)
            view["poster"] = Poster;
        if (Backdrop is not null)
            view["backdrop"] = Backdrop;
        if (WebUrl is not null)
            view[WebUrlProperty] = WebUrl;
        if (Actions is { Count: > 0 })
        {
            var actions = new JsonObject();
            foreach (var (name, action) in Actions)
                actions[name] = action.ToJson();
            view[ActionsProperty] = actions;
        }
        return view;
    }

    /// <summary>Position over length, or <c>null</c> without a position or a length.</summary>
    public static double? ProgressOf(double? position, double? length) =>
        position is > 0 && length is > 0 ? position.Value / length.Value : null;
}

/// <summary>
/// One per-entry call target in <c>view.actions</c>: the full <c>/api/v1/...</c> URL of one public operation and the
/// JSON body that operation needs for this entry. Operation and method are fixed per action name
/// (<see cref="ModelActions"/>), so a view binds <c>view.actions.&lt;name&gt;.url</c> and <c>.body.&lt;field&gt;</c>.
/// </summary>
public sealed record ModelAction(string Url, JsonObject? Body = null)
{
    public const string SchemaName = nameof(ModelAction);

    public JsonObject ToJson()
    {
        var action = new JsonObject { ["url"] = Url };
        if (Body is not null)
            action["body"] = Body.DeepClone();
        return action;
    }
}

/// <summary>Routes of the covered views an enriched model points to (VIEWS.md 8).</summary>
public static class ModelRoutes
{
    public static string? Item(string? id) => id is null ? null : "item/" + id;

    public static string? Person(string? id) => id is null ? null : "person/" + id;

    public static string? Collection(string? id) => id is null ? null : "collection/" + id;

    public static string? Playlist(string? id) => id is null ? null : "playlist/" + id;

    /// <summary><c>livetv/channels/{id}</c>, the channel editor (only for a channel the caller may edit).</summary>
    public static string? ChannelEditor(string? id) => id is null ? null : "livetv/channels/" + id;

    /// <summary><c>addon/snugshelf.youtube/library/{libraryId}/channel/{channelId}</c>, the uploads of a subscribed YouTube channel.</summary>
    public static string? YouTubeChannel(Guid? libraryId, string? channelId) =>
        libraryId is null || channelId is null ? null : YouTube($"library/{libraryId}/channel/{channelId}");

    /// <summary><c>addon/snugshelf.youtube/library/{libraryId}/playlist/{playlistId}</c>, an own YouTube playlist.</summary>
    public static string? YouTubePlaylist(Guid? libraryId, string? playlistId) =>
        libraryId is null || playlistId is null ? null : YouTube($"library/{libraryId}/playlist/{playlistId}");

    /// <summary><c>feed-entry/{id}</c>, the page of a feed entry with its play action.</summary>
    public static string? FeedEntry(string? id) => id is null ? null : "feed-entry/" + id;

    /// <summary><c>discover/{kind}/{catalogueId}</c>.</summary>
    public static string? Discover(string? kind, string? catalogueId) =>
        kind is null || catalogueId is null ? null : $"discover/{kind}/{catalogueId}";

    private static string YouTube(string route) => AddonContributionValidator.RoutePattern(YouTubeStoreLayout.AddonId, route);
}
