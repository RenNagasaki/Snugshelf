using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes;
using Snugshelf.Server.Views.Routes.Other;

namespace Snugshelf.Server.Views.Kinds.YouTube;

/// <summary>
/// <c>library/{id}</c> of a YouTube library (VIEWS.md 8.2, D155 (i); moves into the YouTube addon in wave 2, ADDONS.md
/// 5.2): the follow form (<c>followYouTubeChannels</c>), the followed channels as a <c>hubRow</c> over
/// <c>listYouTubeChannels</c> with "Unfollow" through <c>view.actions.unfollow</c> (<c>unfollowYouTubeChannel</c>) and
/// the newest videos as a <c>posterGrid</c> over <c>listYouTubeVideos</c> (cursor <c>before</c>; the sub-route <c>videos?before=</c> starts at a cursor), each card bound to the enriched
/// <c>YouTubeVideoView</c> with a watched toggle over <c>view.actions.watched</c>/<c>unwatched</c>
/// (<c>setYouTubeVideoState</c>). Playing a video hands over to the <c>youtube-embed</c> engine with <c>videoId</c> and
/// <c>libraryId</c>; a client without the engine or a web engine gets a hand-off to the video's YouTube page, bound to the
/// entry's <c>view.webUrl</c>. Sources: <c>getYouTubeLibrary</c>, <c>listYouTubeChannels</c>,
/// <c>listYouTubeVideos</c>.
/// </summary>
public sealed class YouTubeLibraryViewBuilder(YouTubeChannelService youTube, ViewModels models, IServerTexts texts) : ILibraryViewBuilder
{
    public const string VideosRoute = "videos";
    public const string FollowSection = "follow";
    public const string ChannelsSection = "channels";
    public const string VideosSection = "videos";

    public bool CanBuild(string libraryType) => string.Equals(libraryType, LibraryTypeNames.YouTube, StringComparison.Ordinal);

    public async Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, libraryId) = (request.View, request.Library.Id);
        if (request.SubRoute is not (null or VideosRoute))
            return null;
        if ((await youTube.LibraryAsync(view.Viewer, libraryId, cancellationToken).ConfigureAwait(false)).Value is not { } library)
            return null;
        var before = request.SubRoute == VideosRoute ? view.QueryValue("before") : null;
        var feed = (await youTube.FeedAsync(view.Viewer, libraryId, null, before, YouTubeChannelService.DefaultLimit, cancellationToken).ConfigureAwait(false)).Value;
        var stale = new[] { $"{ClientEventTypes.LibraryChanged}:{libraryId}" };

        var sections = new List<ViewSection>();
        if (request.SubRoute is null)
        {
            var followed = (await youTube.ListAsync(view.Viewer, libraryId, cancellationToken).ConfigureAwait(false)).Value ?? [];
            sections.Add(ViewBlocks.Section(FollowSection, Follow(view.Language, library), Text(view, TextKeys.OtherYouTubeFollowTitle)));
            sections.Add(Channels(view, libraryId, followed, stale));
        }
        sections.Add(Videos(view, libraryId, before, feed, stale));
        return view.Document(library.Name, ViewKind.Page, sections);
    }

    private string Text(ViewRequest view, string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(view.Language, key, arguments);

    private Block Follow(string language, YouTubeLibraryView library) =>
        OtherBlocks.Form(
            [
                OtherBlocks.Field("multiSelect", "channels", texts.Format(language, TextKeys.OtherYouTubeFollowLabel),
                    help: texts.Format(language, library.HandlesSupported ? TextKeys.OtherYouTubeFollowHelpHandles : TextKeys.OtherYouTubeFollowHelpIds),
                    required: true, options: [], extra: ValueMap.Of(("custom", true), ("maxItems", YouTubeChannelService.MaxInputsPerRequest))),
            ],
            new JsonObject { ["channels"] = new JsonArray() },
            OtherBlocks.Submit("followYouTubeChannels", "POST", $"youtube/libraries/{library.LibraryId}/channels",
                OtherBlocks.Refresh(ChannelsSection, VideosSection)),
            texts.Format(language, TextKeys.OtherYouTubeFollow));

    private ViewSection Channels(ViewRequest view, Guid libraryId, IReadOnlyList<YouTubeChannelView> followed, string[] staleOn)
    {
        var unfollow = Text(view, TextKeys.OtherYouTubeUnfollow);
        var row = OtherBlocks.BoundRow("title", "labels.subtitle",
            ViewBlocks.Button(unfollow,
                EntryActions.Call(EnrichedModels.YouTubeChannelView, ModelActions.Unfollow, OtherBlocks.Refresh(ChannelsSection, VideosSection),
                    OtherBlocks.Destructive(unfollow, unfollow, Text(view, TextKeys.OtherYouTubeUnfollowText))),
                style: "secondary"));
        return ViewBlocks.Section(
            ChannelsSection,
            ViewBlocks.ListOf("hubRow", row),
            title: Text(view, TextKeys.OtherYouTubeChannels),
            data: models.List(EnrichedModels.YouTubeChannelView, followed, SourceLink.For("listYouTubeChannels", $"youtube/libraries/{libraryId}/channels")),
            staleOn: staleOn,
            empty: ViewBlocks.EmptyState(Text(view, TextKeys.OtherYouTubeChannelsNone)));
    }

    private ViewSection Videos(ViewRequest view, Guid libraryId, string? before, YouTubeFeedPage? feed, string[] staleOn)
    {
        var model = EnrichedModels.YouTubeVideoView;
        var path = $"youtube/libraries/{libraryId}/videos";
        var limit = ("limit", (object?)YouTubeChannelService.DefaultLimit);
        var next = feed?.NextBefore is { } cursor ? SourceLink.WithQuery(path, SourceLink.Query(("before", cursor), limit)) : null;
        var source = SourceLink.For("listYouTubeVideos", SourceLink.WithQuery(path, SourceLink.Query(("before", before), limit)), next);

        var play = new EngineAction
        {
            Engine = ViewEngines.YouTubeEmbed,
            Params = ValueMap.Of(("videoId", PropValue.Bind("videoId")), ("libraryId", libraryId.ToString())),
        }.WebUrl(PropValue.Bind(ModelView.Property + "." + ModelView.WebUrlProperty));
        var card = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(
                ("title", PropValue.Bind("title")),
                ("subtitle", PropValue.Bind("labels.subtitle")),
                ("image", PropValue.Bind("view.poster")),
                ("watched", PropValue.Bind("watched")),
                ("badge", PropValue.Bind("labels.unavailable")),
                ("style", "landscape")),
            Action = play,
            A11y = new BlockA11y { Label = Text(view, TextKeys.ViewPlay) },
        };
        var watched = ViewBlocks.Button(Text(view, TextKeys.OtherYouTubeWatched), new ToggleAction
        {
            Bind = "watched",
            On = EntryActions.Call(model, ModelActions.Watched, null, null, "watched"),
            Off = EntryActions.Call(model, ModelActions.Unwatched, null, null, "watched"),
        }, icon: "check", style: "plain");
        return ViewBlocks.Section(
            VideosSection,
            ViewBlocks.ListOf("posterGrid", new Block { Type = "stack", V = 1, Props = ValueMap.Of(("axis", "vertical")), Children = [card, watched] }),
            title: Text(view, TextKeys.OtherYouTubeVideos),
            data: models.List(model, feed?.Items ?? [], source),
            staleOn: staleOn,
            empty: ViewBlocks.EmptyState(Text(view, TextKeys.OtherYouTubeVideosNone)));
    }
}
