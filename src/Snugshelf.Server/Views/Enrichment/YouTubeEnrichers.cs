using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// <c>YouTubeVideoView</c>: channel and relative publish time (<c>subtitle</c>), <c>relative</c>; the thumbnail as poster;
/// the video's YouTube watch page as <c>webUrl</c>; with the library of the request (<c>libraryId</c> of the YouTube
/// operation) <c>watched</c> and <c>unwatched</c> (<c>setYouTubeVideoState</c>), both always, so a toggle has both sides.
/// </summary>
public sealed class YouTubeVideoEnricher(ILabelFormatter labels) : IModelEnricher
{
    public string Model => EnrichedModels.YouTubeVideoView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var language = scope.Language;
        var relative = Time(entry, "publishedAt") is { } at ? labels.Relative(at, language) : null;
        var videoId = String(entry, "videoId");
        var library = scope.Request.GuidValue("libraryId");
        var path = $"youtube/libraries/{library}/videos/{(videoId is null ? null : Uri.EscapeDataString(videoId))}/state";
        var known = library is not null && videoId is not null;
        EnrichmentScope.Write(entry,
            new LabelSet()
                .Add("subtitle", LabelSet.Join(String(entry, "channelTitle"), relative))
                .Add("relative", relative),
            new ModelView(null, null, String(entry, "thumbUrl"), null, new ActionSet()
                .Add(known, ModelActions.Watched, path, new JsonObject { ["watched"] = true })
                .Add(known, ModelActions.Unwatched, path, new JsonObject { ["watched"] = false })
                .ToMap())
            {
                WebUrl = videoId is null ? null : ExternalLinks.YouTubeWatch(videoId),
            });
    }
}

/// <summary>
/// <c>YouTubeSubscriptionView</c> (<c>listYouTubeSubscriptions</c>): the channel avatar as poster, the route of its
/// uploads (<c>addon/snugshelf.youtube/library/{libraryId}/channel/{channelId}</c>) and, with the library of the request, <c>bellOn</c> and
/// <c>bellOff</c> (<c>setYouTubeChannelBell</c>), both always, so a toggle has both sides.
/// </summary>
public sealed class YouTubeSubscriptionEnricher : IModelEnricher
{
    public string Model => EnrichedModels.YouTubeSubscriptionView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var channelId = String(entry, "channelId");
        var library = scope.Request.GuidValue("libraryId");
        var known = channelId is not null && library is not null && scope.Caller is not null;
        var path = $"youtube/libraries/{library}/channels/{(channelId is null ? null : Uri.EscapeDataString(channelId))}/bell";
        EnrichmentScope.Write(entry, new LabelSet(),
            new ModelView(ModelRoutes.YouTubeChannel(library, channelId), null, String(entry, "thumbUrl"), null, new ActionSet()
                .Add(known, ModelActions.BellOn, path, new JsonObject { ["on"] = true })
                .Add(known, ModelActions.BellOff, path, new JsonObject { ["on"] = false })
                .ToMap()));
    }
}

/// <summary><c>YouTubePlaylistSummary</c> (<c>listYouTubePlaylists</c>): the thumbnail as poster and the route <c>addon/snugshelf.youtube/library/{libraryId}/playlist/{playlistId}</c>.</summary>
public sealed class YouTubePlaylistEnricher : IModelEnricher
{
    public string Model => EnrichedModels.YouTubePlaylistSummary;

    public void Enrich(JsonObject entry, EnrichmentScope scope) =>
        EnrichmentScope.Write(entry, new LabelSet(),
            new ModelView(ModelRoutes.YouTubePlaylist(scope.Request.GuidValue("libraryId"), String(entry, "playlistId")), null, String(entry, "thumbUrl"), null));
}
