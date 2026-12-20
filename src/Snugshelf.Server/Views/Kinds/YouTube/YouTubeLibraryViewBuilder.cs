using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Entities;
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
/// <c>library/{id}</c> of a YouTube library and its sub-routes (VIEWS.md 8.2, D164; a built-in contribution, D168 (2); the YouTube addon plan moves it to
/// <c>addon/snugshelf.youtube/</c>), all live from the caller's linked account. Without an active link one <c>emptyState</c>:
/// the hand-off to the WebUI page <c>/account/youtube</c> to link or relink, or without an OAuth client the admin hint.
/// With a link: the subscriptions as a <c>hubRow</c> over <c>listYouTubeSubscriptions</c> (each opens
/// <c>channel/{channelId}</c>, the bell a toggle over <c>view.actions.bellOn</c>/<c>bellOff</c>), the new videos as a
/// <c>posterGrid</c> over <c>listYouTubeVideos</c> and the own playlists as a <c>hubRow</c> over
/// <c>listYouTubePlaylists</c> (each opens <c>playlist/{playlistId}</c>). Sub-routes: <c>videos</c> (the feed from a cursor
/// <c>before</c>), <c>channel/{channelId}</c> (uploads, <c>page</c>) and <c>playlist/{playlistId}</c> (entries). Video
/// cards hand over to <c>youtube-embed</c> with <c>videoId</c>, <c>libraryId</c> and <c>from</c> (the list it was opened
/// from), else to <c>view.webUrl</c>; each has a watched toggle over <c>view.actions.watched</c>/<c>unwatched</c>.
/// </summary>
public sealed class YouTubeLibraryViewBuilder(YouTubeLibraryService youTube, ViewModels models, WebUiPages pages, IServerTexts texts) : LibraryViewContributor
{
    public const string VideosRoute = "videos";
    public const string ChannelRoute = "channel/";
    public const string PlaylistRoute = "playlist/";
    public const string LinkSection = "link";
    public const string SubscriptionsSection = "subscriptions";
    public const string VideosSection = "videos";
    public const string PlaylistsSection = "playlists";
    public const string UploadsSection = "uploads";
    public const string EntriesSection = "entries";

    /// <summary>The built-in type this view answers.</summary>
    public static bool Covers(ILibraryTypeHandler type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return string.Equals(type.LibraryType, LibraryTypeNames.YouTube, StringComparison.Ordinal);
    }

    public override async Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, libraryId, sub) = (request.View, request.Library.Id, request.SubRoute);
        string? channelId = null, playlistId = null;
        if (sub?.StartsWith(ChannelRoute, StringComparison.Ordinal) == true)
        {
            channelId = sub[ChannelRoute.Length..];
            if (!YouTubeIds.IsChannelId(channelId))
                return null;
        }
        else if (sub?.StartsWith(PlaylistRoute, StringComparison.Ordinal) == true)
        {
            playlistId = sub[PlaylistRoute.Length..];
            if (!YouTubeIds.IsPlaylistId(playlistId))
                return null;
        }
        else if (sub is not (null or VideosRoute))
        {
            return null;
        }
        if ((await youTube.LibraryAsync(view.Viewer, libraryId, cancellationToken).ConfigureAwait(false)).Value is not { } library)
            return null;
        if (library.State != YouTubeAccountLink.Active)
            return view.Document(library.Name, ViewKind.Page, [LinkPrompt(view, library)]);
        var stale = new[] { $"{ClientEventTypes.LibraryChanged}:{libraryId}" };

        if (channelId is not null)
        {
            var uploads = await youTube.UploadsAsync(view.Viewer, libraryId, channelId, view.QueryValue("page"), cancellationToken).ConfigureAwait(false);
            if (uploads.Code is YouTubeErrors.NotSubscribed)
                return null;
            return view.Document(uploads.Value?.Title ?? library.Name, ViewKind.Page, [Uploads(view, libraryId, channelId, uploads, stale)]);
        }
        if (playlistId is not null)
        {
            var playlist = await youTube.PlaylistAsync(view.Viewer, libraryId, playlistId, cancellationToken).ConfigureAwait(false);
            if (playlist.Code is YouTubeErrors.PlaylistNotFound)
                return null;
            return view.Document(playlist.Value?.Title ?? library.Name, ViewKind.Page, [Entries(view, libraryId, playlistId, playlist)]);
        }

        var before = sub == VideosRoute ? view.QueryValue("before") : null;
        var feed = await youTube.FeedAsync(view.Viewer, libraryId, before, YouTubeLibraryService.DefaultLimit, cancellationToken).ConfigureAwait(false);
        var sections = new List<ViewSection>();
        if (sub is null)
        {
            var subscriptions = await youTube.SubscriptionsAsync(view.Viewer, libraryId, cancellationToken).ConfigureAwait(false);
            sections.Add(Subscriptions(view, libraryId, subscriptions));
        }
        sections.Add(Feed(view, libraryId, before, feed, stale));
        if (sub is null)
        {
            var playlists = await youTube.PlaylistsAsync(view.Viewer, libraryId, cancellationToken).ConfigureAwait(false);
            sections.Add(Playlists(view, libraryId, playlists));
        }
        return view.Document(library.Name, ViewKind.Page, sections);
    }

    private string Text(ViewRequest view, string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(view.Language, key, arguments);

    private ViewSection LinkPrompt(ViewRequest view, YouTubeLibraryView library)
    {
        Block prompt;
        if (!library.LinkAvailable)
        {
            prompt = ViewBlocks.EmptyState(Text(view, TextKeys.OtherYouTubeNotAvailableTitle), Text(view, TextKeys.OtherYouTubeNotAvailableText));
        }
        else
        {
            var relink = library.State == YouTubeAccountLink.NeedsRelink;
            var label = Text(view, relink ? TextKeys.OtherYouTubeAccountRelink : TextKeys.OtherYouTubeAccountLink);
            prompt = ViewBlocks.EmptyState(
                Text(view, relink ? TextKeys.OtherYouTubeRelinkTitle : TextKeys.OtherYouTubeLinkTitle),
                Text(view, relink ? TextKeys.OtherYouTubeRelinkText : TextKeys.OtherYouTubeLinkText),
                action: new HandoffAction { Url = pages.Url(WebUiPages.YouTubeAccount), Label = label },
                actionLabel: label);
        }
        return ViewBlocks.Section(LinkSection, prompt);
    }

    /// <summary>Text of an empty list: the reason when YouTube could not be asked, else <paramref name="noneKey"/>.</summary>
    private Block Empty<T>(ViewRequest view, YouTubeResult<T> result, string noneKey) =>
        ViewBlocks.EmptyState(Text(view, result.Code switch
        {
            null => noneKey,
            YouTubeErrors.QuotaExceeded => TextKeys.OtherYouTubeQuota,
            YouTubeErrors.NeedsRelink => TextKeys.OtherYouTubeRelinkText,
            _ => TextKeys.OtherYouTubeUnreachable,
        }));

    private ViewSection Subscriptions(ViewRequest view, Guid libraryId, YouTubeResult<YouTubeSubscriptionPage> subscriptions)
    {
        var model = EnrichedModels.YouTubeSubscriptionView;
        var tile = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("title")), ("image", PropValue.Bind("view.poster")), ("style", "square")),
            Action = new NavigateAction { Route = PropValue.Bind("view.route") },
        };
        var bell = ViewBlocks.Button(Text(view, TextKeys.OtherYouTubeBell), new ToggleAction
        {
            Bind = "bell",
            On = EntryActions.Call(model, ModelActions.BellOn, null, null, "on"),
            Off = EntryActions.Call(model, ModelActions.BellOff, null, null, "on"),
        }, icon: "bell-ring", style: "plain");
        return ViewBlocks.Section(
            SubscriptionsSection,
            ViewBlocks.ListOf("hubRow", OtherBlocks.Stack("vertical", [tile, bell])),
            title: Text(view, TextKeys.OtherYouTubeSubscriptions),
            data: models.List(model, subscriptions.Value?.Items ?? [],
                SourceLink.For("listYouTubeSubscriptions", $"youtube/libraries/{libraryId}/channels")),
            empty: Empty(view, subscriptions, TextKeys.OtherYouTubeSubscriptionsNone));
    }

    private ViewSection Feed(ViewRequest view, Guid libraryId, string? before, YouTubeResult<YouTubeFeedPage> feed, string[] staleOn)
    {
        var path = $"youtube/libraries/{libraryId}/videos";
        var limit = ("limit", (object?)YouTubeLibraryService.DefaultLimit);
        var next = feed.Value?.NextBefore is { } cursor ? SourceLink.WithQuery(path, SourceLink.Query(("before", cursor), limit)) : null;
        var source = SourceLink.For("listYouTubeVideos", SourceLink.WithQuery(path, SourceLink.Query(("before", before), limit)), next);
        return ViewBlocks.Section(
            VideosSection,
            VideoGrid(view, libraryId, YouTubeSource.Feed),
            title: Text(view, TextKeys.OtherYouTubeVideos),
            data: models.List(EnrichedModels.YouTubeVideoView, feed.Value?.Items ?? [], source),
            staleOn: staleOn,
            empty: Empty(view, feed, TextKeys.OtherYouTubeVideosNone));
    }

    private ViewSection Uploads(ViewRequest view, Guid libraryId, string channelId, YouTubeResult<YouTubeChannelUploads> uploads, string[] staleOn)
    {
        var path = $"youtube/libraries/{libraryId}/channels/{channelId}/videos";
        var page = view.QueryValue("page");
        var next = uploads.Value?.NextPage is { } token ? SourceLink.WithQuery(path, SourceLink.Query(("page", token))) : null;
        var source = SourceLink.For("listYouTubeChannelUploads", SourceLink.WithQuery(path, SourceLink.Query(("page", page))), next);
        return ViewBlocks.Section(
            UploadsSection,
            VideoGrid(view, libraryId, $"{YouTubeSource.Channel}:{channelId}"),
            title: Text(view, TextKeys.OtherYouTubeUploads),
            data: models.List(EnrichedModels.YouTubeVideoView, uploads.Value?.Items ?? [], source),
            staleOn: staleOn,
            empty: Empty(view, uploads, TextKeys.OtherYouTubeUploadsNone));
    }

    private ViewSection Entries(ViewRequest view, Guid libraryId, string playlistId, YouTubeResult<YouTubePlaylistDetail> playlist) =>
        ViewBlocks.Section(
            EntriesSection,
            VideoGrid(view, libraryId, $"{YouTubeSource.Playlist}:{playlistId}", "list"),
            title: Text(view, TextKeys.OtherYouTubeEntries),
            data: models.List(EnrichedModels.YouTubeVideoView, playlist.Value?.Items ?? [],
                SourceLink.For("getYouTubePlaylist", $"youtube/libraries/{libraryId}/playlists/{playlistId}")),
            empty: Empty(view, playlist, TextKeys.OtherYouTubePlaylistEmpty));

    private ViewSection Playlists(ViewRequest view, Guid libraryId, YouTubeResult<YouTubePlaylistSummaryPage> playlists)
    {
        var tile = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("title")), ("image", PropValue.Bind("view.poster")), ("style", "landscape")),
            Action = new NavigateAction { Route = PropValue.Bind("view.route") },
        };
        return ViewBlocks.Section(
            PlaylistsSection,
            ViewBlocks.ListOf("hubRow", tile),
            title: Text(view, TextKeys.OtherYouTubePlaylists),
            data: models.List(EnrichedModels.YouTubePlaylistSummary, playlists.Value?.Items ?? [],
                SourceLink.For("listYouTubePlaylists", $"youtube/libraries/{libraryId}/playlists")),
            empty: Empty(view, playlists, TextKeys.OtherYouTubePlaylistsNone));
    }

    /// <summary>A grid (or list) of video cards that play in <c>youtube-embed</c> with <paramref name="from"/>, each with its watched toggle.</summary>
    private Block VideoGrid(ViewRequest view, Guid libraryId, string from, string type = "posterGrid")
    {
        var model = EnrichedModels.YouTubeVideoView;
        var play = new EngineAction
        {
            Engine = ViewEngines.YouTubeEmbed,
            Params = ValueMap.Of(("videoId", PropValue.Bind("videoId")), ("libraryId", libraryId.ToString()), ("from", from)),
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
        return ViewBlocks.ListOf(type, new Block { Type = "stack", V = 1, Props = ValueMap.Of(("axis", "vertical")), Children = [card, watched] });
    }
}
