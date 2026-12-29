using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The sections of the library pages. Each names the host's operation as <c>source</c> with the first page inline, so the
/// host adds <c>labels</c>, <c>view</c> and <c>view.actions</c>, which the templates bind. A list YouTube gave no answer for is
/// empty with the reason as its text. Video cards play in <c>youtube-embed</c> with <c>from</c>, the list they were opened
/// from, else the client opens <c>view.webUrl</c>.
/// </summary>
internal sealed class YouTubeSections(IAddonTexts texts, IViewLinks links)
{
    /// <summary>The WebUI page that runs the Google consent.</summary>
    public const string AccountPage = "/account/youtube";

    /// <summary>The host sends no more inline entries per section (VIEWS.md 4.4).</summary>
    private const int MaxInlineEntries = 60;

    public ViewSection LinkPrompt(string language, YouTubeLibraryView library)
    {
        ArgumentNullException.ThrowIfNull(library);
        if (!library.LinkAvailable)
            return YouTubeBlocks.Section("link", EmptyState(Text(language, YouTubeTexts.NotAvailableTitle), Text(language, YouTubeTexts.NotAvailableText)));
        var relink = library.State == YouTubeLink.NeedsRelink;
        return YouTubeBlocks.Section("link", EmptyState(
            Text(language, relink ? YouTubeTexts.RelinkTitle : YouTubeTexts.LinkTitle),
            Text(language, relink ? YouTubeTexts.RelinkText : YouTubeTexts.LinkText),
            LinkAccount(language, relink)));
    }

    /// <summary>The hand-off to the page that links the account, or links it again.</summary>
    public HandoffAction LinkAccount(string language, bool relink) =>
        new() { Url = links.GetWebUiUrl(AccountPage), Label = Text(language, relink ? YouTubeTexts.AccountRelink : YouTubeTexts.AccountLink) };

    public ViewSection Subscriptions(YouTubePageRequest page, YouTubeResult<YouTubeSubscriptionPage> subscriptions)
    {
        var language = page.View.Language;
        var bell = YouTubeBlocks.Toggle(Text(language, YouTubeTexts.Bell), "bell-ring", "bell", YouTubeOperations.SetYouTubeChannelBell, "bellOn", "bellOff", "on");
        return YouTubeBlocks.Section(
            "subscriptions",
            ListOf("hubRow", YouTubeBlocks.Stack(Tile("square"), bell)),
            Text(language, YouTubeTexts.Subscriptions),
            Data("YouTubeSubscriptionView", subscriptions.Value?.Items, YouTubeOperations.ListYouTubeSubscriptions, Url(page, "channels")),
            empty: Empty(language, subscriptions, YouTubeTexts.SubscriptionsNone));
    }

    public ViewSection Feed(YouTubePageRequest page, string? before, YouTubeResult<YouTubeFeedPage> feed)
    {
        var language = page.View.Language;
        return YouTubeBlocks.Section(
            "videos",
            Videos(page, YouTubeSource.Feed, "posterGrid"),
            Text(language, YouTubeTexts.Videos),
            Data("YouTubeVideoView", feed.Value?.Items, YouTubeOperations.ListYouTubeVideos, From(before), feed.Value?.NextBefore is { } next ? From(next) : null),
            StaleOnLibrary(page),
            Empty(language, feed, YouTubeTexts.VideosNone));

        string From(string? cursor) =>
            Url(page, "videos", ("before", cursor), ("limit", YouTubeLibraryService.DefaultLimit.ToString(CultureInfo.InvariantCulture)));
    }

    public ViewSection Playlists(YouTubePageRequest page, YouTubeResult<YouTubePlaylistSummaryPage> playlists)
    {
        var language = page.View.Language;
        return YouTubeBlocks.Section(
            "playlists",
            ListOf("hubRow", Tile("landscape")),
            Text(language, YouTubeTexts.Playlists),
            Data("YouTubePlaylistSummary", playlists.Value?.Items, YouTubeOperations.ListYouTubePlaylists, Url(page, "playlists")),
            empty: Empty(language, playlists, YouTubeTexts.PlaylistsNone));
    }

    public ViewSection Uploads(YouTubePageRequest page, string channelId, string? token, YouTubeResult<YouTubeChannelUploads> uploads)
    {
        var language = page.View.Language;
        return YouTubeBlocks.Section(
            "uploads",
            Videos(page, $"{YouTubeSource.Channel}:{channelId}", "posterGrid"),
            Text(language, YouTubeTexts.Uploads),
            Data("YouTubeVideoView", uploads.Value?.Items, YouTubeOperations.ListYouTubeChannelUploads, From(token), uploads.Value?.NextPage is { } next ? From(next) : null),
            StaleOnLibrary(page),
            Empty(language, uploads, YouTubeTexts.UploadsNone));

        string From(string? at) => Url(page, $"channels/{channelId}/videos", ("page", at));
    }

    public ViewSection Entries(YouTubePageRequest page, string playlistId, YouTubeResult<YouTubePlaylistDetail> playlist)
    {
        var language = page.View.Language;
        return YouTubeBlocks.Section(
            "entries",
            Videos(page, $"{YouTubeSource.Playlist}:{playlistId}", "list"),
            Text(language, YouTubeTexts.Entries),
            Data("YouTubeVideoView", playlist.Value?.Items, YouTubeOperations.GetYouTubePlaylist, Url(page, $"playlists/{playlistId}")),
            empty: Empty(language, playlist, YouTubeTexts.PlaylistEmpty));
    }

    private string Text(string language, string key) => texts.Format(language, key);

    private Block Empty<T>(string language, YouTubeResult<T> result, string noneKey) =>
        EmptyState(Text(language, result.Code switch
        {
            null => noneKey,
            YouTubeErrors.QuotaExceeded => YouTubeTexts.Quota,
            YouTubeErrors.NeedsRelink => YouTubeTexts.RelinkText,
            _ => YouTubeTexts.Unreachable,
        }));

    private Block Videos(YouTubePageRequest page, string from, string listType)
    {
        var language = page.View.Language;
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
            Action = links.WithWebPage(new EngineAction
            {
                Engine = Engines.YouTubeEmbed,
                Params = ValueMap.Of(("videoId", PropValue.Bind("videoId")), ("libraryId", page.LibraryId.ToString()), ("from", from)),
            }, PropValue.Bind("view.webUrl")),
            A11y = new BlockA11y { Label = Text(language, YouTubeTexts.Play) },
        };
        var watched = YouTubeBlocks.Toggle(Text(language, YouTubeTexts.Watched), "check", "watched", YouTubeOperations.SetYouTubeVideoState,
            "watched", "unwatched", "watched");
        return ListOf(listType, YouTubeBlocks.Stack(card, watched));
    }

    private static Block Tile(string style) =>
        new()
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("title")), ("image", PropValue.Bind("view.poster")), ("style", style)),
            Action = new NavigateAction { Route = PropValue.Bind("view.route") },
        };

    private static Block ListOf(string type, Block item) => new() { Type = type, V = 1, Item = item };

    private static Block EmptyState(string title, string? text = null, HandoffAction? action = null)
    {
        var props = ValueMap.Of(("title", title));
        if (text is not null)
            props = props.With("text", text);
        return action is null
            ? new Block { Type = "emptyState", V = 1, Props = props }
            : new Block { Type = "emptyState", V = 1, Props = props.With("actionLabel", action.Label), Action = action, A11y = new BlockA11y { Label = action.Label } };
    }

    private static string Url(YouTubePageRequest page, string path, params IEnumerable<(string Name, string? Value)> query) =>
        YouTubeBlocks.Url($"libraries/{page.LibraryId}/{path}", query);

    private static IReadOnlyList<string> StaleOnLibrary(YouTubePageRequest page) => [$"library-changed:{page.LibraryId}"];

    private static SectionData Data<T>(string model, IReadOnlyList<T>? items, string operation, string url, string? next = null) =>
        new()
        {
            Model = model,
            Items = new JsonArray([.. (items ?? []).Take(MaxInlineEntries).Select(i => JsonSerializer.SerializeToNode(i, JsonSerializerOptions.Web))]),
            Source = new DataSource { Operation = operation, Url = url, Next = next },
        };
}
