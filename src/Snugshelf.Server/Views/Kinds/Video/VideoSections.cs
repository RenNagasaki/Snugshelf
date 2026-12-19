using System.Globalization;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Configuration;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes.Items;

namespace Snugshelf.Server.Views.Kinds.Video;

/// <summary>What the action bar of a video item offers besides play and watched.</summary>
internal sealed record VideoActions(
    Guid? PlayItemId = null,
    bool Resume = false,
    VideoTrailer? Trailer = null,
    bool Favorite = false,
    bool Watchlist = false,
    bool Recommend = false,
    Block? Review = null);

/// <summary>The trailer the action bar plays: the YouTube video id.</summary>
internal sealed record VideoTrailer(string Key);

/// <summary>
/// The sections the video item views share (VIEWS.md 8.2 "item/{id}", 8.4 "Movie detail"): <c>detailHeader</c>,
/// <c>actionBar</c>, <c>versionPicker</c>, <c>castRow</c>, the image gallery of the extras and the episode list of a
/// season. Every source is the operation the WebUI detail page uses (<c>getItem</c>, <c>getItemChildren</c>,
/// <c>getItemExtras</c>), every action an operation of the item (<c>setItemState</c>, <c>keepItem</c>, <c>unkeepItem</c>).
/// </summary>
public sealed class VideoSections(
    ItemService items,
    ItemExtrasService extras,
    ServerSettingsService settings,
    SocialSections social,
    ViewModels models,
    IServerTexts texts,
    ILabelFormatter labels,
    SettingsLoadResult loaded,
    IItemKinds kinds)
{
    public const string HeaderSection = "header";
    public const string ActionsSection = "actions";
    public const string VersionsSection = "versions";
    public const string CastSection = "cast";
    public const string GallerySection = "gallery";
    public const string SeasonsSection = "seasons";
    public const string EpisodesSection = "episodes";

    /// <summary>The document with the item's backdrop as <c>appearance.backdrop</c> when the server shows backdrops.</summary>
    internal async Task<ViewDocument> DocumentAsync(ViewRequest request, ItemView item, IReadOnlyList<ViewSection> sections, CancellationToken cancellationToken)
    {
        var document = request.Document(item.Title, ViewKind.Page, sections);
        var backdrop = item.Images.FirstOrDefault(i => i.Kind == ImageKind.Backdrop);
        if (backdrop is null || !(await settings.PresentationAsync(cancellationToken).ConfigureAwait(false)).BackdropEnabled)
            return document;
        return document with { Appearance = document.Appearance with { Backdrop = new ViewImage { Url = backdrop.Url } } };
    }

    /// <summary>
    /// <c>detailHeader</c> over <c>getItem</c> (8.4): title, meta line, overview and poster bound to the enriched
    /// <c>ItemView</c>; episodes add their code as subtitle. From the play target: <c>progress</c>
    /// (<see cref="PlayTargetRules.Progress"/>) and, on a show or season, <c>caption</c> with the target's season and
    /// episode, both literal and only when set.
    /// </summary>
    internal ViewSection Header(ViewRequest request, ItemView item, PlayTargetView? target, bool subtitle = false)
    {
        var props = new List<KeyValuePair<string, PropValue>> { new("title", PropValue.Bind("title")) };
        if (subtitle)
            props.Add(new("subtitle", PropValue.Bind("labels.subtitle")));
        props.Add(new("meta", PropValue.Bind("labels.meta")));
        props.Add(new("overview", PropValue.Bind("summary")));
        props.Add(new("poster", PropValue.Bind("view.poster")));
        if (target is not null && PlayTargetRules.Progress(target) is { } progress)
            props.Add(new("progress", progress));
        if (target is not null && Caption(request.Language, item.Kind, target) is { } caption)
            props.Add(new("caption", caption));
        return ViewBlocks.Section(
            HeaderSection,
            new Block { Type = "detailHeader", V = 1, Props = new ValueMap(props) },
            data: models.Single("ItemView", item, SourceLink.For("getItem", $"items/{item.Id}")),
            staleOn: [$"{ClientEventTypes.Item}:{item.Id}"]);
    }

    /// <summary>
    /// <c>actionBar</c> (8.4, <c>focus: "initial"</c>): play or resume, trailer, the watched toggle, then the options of
    /// <paramref name="options"/> and keep or stop keeping when a deletion rule or an own keep mark concerns the item.
    /// </summary>
    internal ViewSection Actions(ViewRequest request, ItemView item, VideoActions options)
    {
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var buttons = new List<Block>();
        if (options.PlayItemId is { } playId)
        {
            if (options.Resume)
            {
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsResume), Play(playId, resume: true), icon: "resume", style: "primary"));
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsFromStart), Play(playId, resume: false)));
            }
            else
            {
                buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewPlay), Play(playId, resume: false), icon: "play", style: "primary"));
            }
        }

        buttons.Add(Toggle(item.Id, Text(TextKeys.ViewItemsWatched), "check", "watched"));
        if (options.Trailer is { } trailer)
        {
            var embed = new EngineAction
            {
                Engine = ViewEngines.TrailerEmbed,
                Params = ValueMap.Of(("videoKey", trailer.Key), ("site", "youtube")),
            }.WebUrl(ExternalLinks.YouTubeWatch(trailer.Key));
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsTrailer), embed, icon: "play"));
        }

        if (options.Favorite)
            buttons.Add(Toggle(item.Id, Text(TextKeys.ViewItemsFavorite), "heart", "favorite"));
        if (options.Watchlist)
            buttons.Add(Toggle(item.Id, Text(TextKeys.ViewItemsWatchlist), null, "watchlist"));
        if (options.Recommend)
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsRecommend), new PresentAction { Route = $"item/{item.Id}/recommend" }, icon: "share"));
        if (options.Review is { } review)
            buttons.Add(review);
        var staleOn = new List<string> { $"{ClientEventTypes.ItemState}:{item.Id}" };
        if (Keep(request, item) is { } keep)
        {
            buttons.Add(keep);
            staleOn.Add(ClientEventTypes.CleanupCandidate);
        }

        return ViewBlocks.Section(ActionsSection, new Block { Type = "actionBar", V = 1, Children = buttons }, staleOn: staleOn, focus: SectionFocus.Initial);
    }

    /// <summary><c>versionPicker</c> (props of its <c>select</c> fallback) when the item has more than one media version.</summary>
    internal ViewSection? Versions(ViewRequest request, ItemView item)
    {
        if (item.Versions.Count < 2)
            return null;
        var options = new System.Text.Json.Nodes.JsonArray();
        for (var i = 0; i < item.Versions.Count; i++)
        {
            var version = item.Versions[i];
            var label = version.Name
                ?? (version.Height is { } height ? height.ToString(CultureInfo.InvariantCulture) + "p" : null)
                ?? texts.Format(request.Language, TextKeys.ViewItemsVersionNumbered, new Dictionary<string, object?> { ["n"] = i + 1 });
            options.Add(new System.Text.Json.Nodes.JsonObject { ["value"] = version.Id.ToString(), ["label"] = label });
        }

        var picker = new Block
        {
            Type = "versionPicker",
            V = 1,
            Props = ValueMap.Of(
                ("name", "mediaVersionId"),
                ("label", texts.Format(request.Language, TextKeys.ViewItemsVersion)),
                ("options", options),
                ("value", item.Versions[0].Id.ToString())),
        };
        return ViewBlocks.Section(VersionsSection, picker, staleOn: [$"{ClientEventTypes.Item}:{item.Id}"]);
    }

    /// <summary><c>castRow</c> over the credits of <c>getItem</c> (8.4), <c>null</c> without credits.</summary>
    internal ViewSection? Cast(ViewRequest request, ItemView item) =>
        item.Credits is { Count: > 0 } credits
            ? ViewBlocks.Section(
                CastSection,
                new Block { Type = "castRow", V = 1 },
                title: texts.Format(request.Language, TextKeys.ViewItemsCast),
                data: models.List("ItemCreditView", credits, SourceLink.For("getItem", $"items/{item.Id}")))
            : null;

    /// <summary>The extras of <c>getItemExtras</c>: empty for kinds without, without a TMDB id or on a TMDB failure.</summary>
    internal async Task<ItemExtrasView> ExtrasAsync(ViewRequest request, Guid itemId, CancellationToken cancellationToken) =>
        await extras.GetAsync(request.Viewer, itemId, cancellationToken).ConfigureAwait(false) ?? ItemExtrasView.Empty;

    /// <summary>The first trailer, only while the server embeds trailers (<c>trailerEmbedEnabled</c>).</summary>
    internal async Task<VideoTrailer?> TrailerAsync(ItemExtrasView view, CancellationToken cancellationToken) =>
        view.Trailers.Count > 0 && (await settings.PresentationAsync(cancellationToken).ConfigureAwait(false)).TrailerEmbedEnabled
            ? new VideoTrailer(view.Trailers[0].Key)
            : null;

    /// <summary>The image gallery of the extras as a <c>hubRow</c> of decorative thumbnails.</summary>
    internal ViewSection Gallery(ViewRequest request, Guid itemId, ItemExtrasView view)
    {
        var image = new Block
        {
            Type = "image",
            V = 1,
            Props = ValueMap.Of(("url", PropValue.Bind("thumbUrl")), ("aspect", "16:9")),
            A11y = new BlockA11y { Decorative = true },
        };
        return ViewBlocks.Section(
            GallerySection,
            ViewBlocks.ListOf("hubRow", image),
            title: texts.Format(request.Language, TextKeys.ViewItemsGallery),
            data: models.List("DiscoverImageView", view.Gallery, SourceLink.For("getItemExtras", $"items/{itemId}/extras")));
    }

    /// <summary>
    /// The episodes of <paramref name="season"/> as an <c>episodeList</c> of wide cards over <c>getItemChildren</c>, titled
    /// with the season's title (on a show) or "Episodes" (on the season itself).
    /// </summary>
    internal async Task<ViewSection?> EpisodesAsync(ViewRequest request, ItemCard season, bool seasonTitle, CancellationToken cancellationToken)
    {
        var children = (await items.ChildrenAsync(request.Viewer, season.Id, includeRemoved: false, updatedSince: null, cancellationToken).ConfigureAwait(false)).Value;
        if (children is null)
            return null;
        return ViewBlocks.Section(
            EpisodesSection,
            ViewBlocks.ListOf("episodeList", ViewBlocks.ItemCard("landscape", ValueMap.Of(("progress", PropValue.Bind("view.progress")), ("watched", PropValue.Bind("userState.watched"))))),
            title: seasonTitle ? season.Title : texts.Format(request.Language, TextKeys.ViewItemsEpisodes),
            data: models.List("ItemCard", children, SourceLink.For("getItemChildren", $"items/{season.Id}/children")),
            staleOn: [ClientEventTypes.ItemState, $"{ClientEventTypes.LibraryChanged}:{season.LibraryId}"]);
    }

    /// <summary>The seasons of a show (<c>getItemChildren</c>), in the order the operation answers.</summary>
    internal async Task<IReadOnlyList<ItemCard>> ChildrenAsync(ViewRequest request, Guid id, CancellationToken cancellationToken) =>
        (await items.ChildrenAsync(request.Viewer, id, includeRemoved: false, updatedSince: null, cancellationToken).ConfigureAwait(false)).Value ?? [];

    /// <summary>
    /// What "play" starts (<c>getPlayTarget</c>) with its resume state and, for a show, the season to open; the target is
    /// <c>null</c> when nothing is playable, the season to open is set then too.
    /// </summary>
    internal async Task<(PlayTargetView? Target, Guid? OpenSeasonId)> PlayTargetAsync(ViewRequest request, Guid id, CancellationToken cancellationToken)
    {
        var result = await items.PlayTargetAsync(request.Viewer, id, cancellationToken).ConfigureAwait(false);
        return (result.Target, result.Target?.OpenSeasonId ?? result.OpenSeasonId);
    }

    /// <summary>The reviews of a movie or show: the review button for the action bar and the review sections.</summary>
    internal async Task<(Block? Button, IReadOnlyList<ViewSection> Sections)> ReviewsAsync(ViewRequest request, Guid itemId, CancellationToken cancellationToken)
    {
        if (await social.ReviewsAsync(request, itemId, cancellationToken).ConfigureAwait(false) is not { } list)
            return (null, []);
        return (social.ReviewButton(request, itemId, list), social.ReviewSections(request, itemId, list));
    }

    /// <summary>Whether the item can be recommended: a movie or show with a catalogue id (D166).</summary>
    internal static bool Recommendable(ItemView item) =>
        (item.Kind == VideoKinds.Movie || item.Kind == VideoKinds.Show) && item.CatalogueId is not null;

    /// <summary>"Staffel 2 – Folge 3" on a series, "Folge 3" on a series group; <c>null</c> on other roles or without the numbers.</summary>
    private string? Caption(string language, ItemKind kind, PlayTargetView target) => kinds.RoleOf(kind) switch
    {
        ItemKindRole.Series when target is { SeasonNumber: { } season, EpisodeNumber: { } episode } =>
            texts.Format(language, TextKeys.ViewItemsTargetSeasonEpisode, new Dictionary<string, object?> { ["season"] = season, ["episode"] = episode }),
        ItemKindRole.SeriesGroup when target.EpisodeNumber is { } episode =>
            texts.Format(language, TextKeys.ViewItemsTargetEpisode, new Dictionary<string, object?> { ["episode"] = episode }),
        _ => null,
    };

    private static EngineAction Play(Guid itemId, bool resume) =>
        new() { Engine = ViewEngines.VideoPlayer, Params = ValueMap.Of(("itemId", itemId.ToString()), ("resume", resume)) };

    private static Block Toggle(Guid itemId, string label, string? icon, string field)
    {
        var url = SourceLink.Api($"items/{itemId}/state");
        CallAction Set(bool value) => new() { Operation = "setItemState", Method = "PUT", Url = url, Body = ValueMap.Of((field, value)) };
        return ViewBlocks.Button(label, new ToggleAction { Bind = $"userState.{field}", On = Set(true), Off = Set(false) }, icon: icon);
    }

    /// <summary>
    /// Keep (when a deletion rule will delete the item) or stop keeping (an own keep mark) through <c>keepItem</c> and
    /// <c>unkeepItem</c>; <c>null</c> when neither applies.
    /// </summary>
    private Block? Keep(ViewRequest request, ItemView item)
    {
        var url = SourceLink.Api($"items/{item.Id}/keep");
        var refresh = new RefreshThen { Sections = [ActionsSection, HeaderSection] };
        if (item.Cleanup is { KeptByMe: true } kept)
        {
            var label = kept.KeptByMeUntil is { } until
                ? texts.Format(request.Language, TextKeys.ViewItemsKeptUntil, new Dictionary<string, object?> { ["date"] = Day(until, request.Language) })
                : texts.Format(request.Language, TextKeys.ViewItemsUnkeep);
            return ViewBlocks.Button(label, new CallAction { Operation = "unkeepItem", Method = "DELETE", Url = url, Then = refresh });
        }

        return item.Cleanup is { DeleteAt: not null }
            ? ViewBlocks.Button(texts.Format(request.Language, TextKeys.ViewItemsKeep),
                new CallAction { Operation = "keepItem", Method = "POST", Url = url, Body = ValueMap.Empty, Then = refresh })
            : null;
    }

    private string Day(DateTimeOffset at, string language) =>
        labels.AirDate(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, loaded.TimeZone ?? TimeZoneInfo.Utc).DateTime), language);
}
