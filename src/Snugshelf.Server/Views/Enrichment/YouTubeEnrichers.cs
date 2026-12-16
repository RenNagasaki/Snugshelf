using System.Text.Json.Nodes;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using static Snugshelf.Server.Views.Enrichment.JsonRead;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// <c>YouTubeVideoView</c>: channel and relative publish time (<c>subtitle</c>), <c>relative</c>, <c>unavailable</c> for a
/// video the player reported gone; the thumbnail as poster; the video's YouTube watch page as <c>webUrl</c>; with the
/// library of the request (<c>libraryId</c> of the
/// YouTube operation) <c>watched</c> and <c>unwatched</c> (<c>setYouTubeVideoState</c>), both always, so a toggle has both sides.
/// </summary>
public sealed class YouTubeVideoEnricher(ILabelFormatter labels, IServerTexts texts) : IModelEnricher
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
                .Add("relative", relative)
                .Add("unavailable", Bool(entry, "unavailable") ? texts.Format(language, TextKeys.LabelsUnavailable) : null),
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
/// <c>YouTubeChannelView</c> (<c>listYouTubeChannels</c>): "feed unreachable" as <c>subtitle</c> while the feed fails; with
/// the library of the request <c>unfollow</c> (<c>unfollowYouTubeChannel</c>; the list holds only channels the caller follows).
/// </summary>
public sealed class YouTubeChannelEnricher(IServerTexts texts) : IModelEnricher
{
    public string Model => EnrichedModels.YouTubeChannelView;

    public void Enrich(JsonObject entry, EnrichmentScope scope)
    {
        var channelId = String(entry, "channelId");
        var library = scope.Request.GuidValue("libraryId");
        EnrichmentScope.Write(entry,
            new LabelSet().Add("subtitle", Bool(entry, "feedFailing") ? texts.Format(scope.Language, TextKeys.LabelsFeedFailing) : null),
            new ModelView(null, null, null, null, new ActionSet()
                .Add(channelId is not null && library is not null && scope.Caller is not null, ModelActions.Unfollow,
                    $"youtube/libraries/{library}/channels/{(channelId is null ? null : Uri.EscapeDataString(channelId))}")
                .ToMap()));
    }
}
