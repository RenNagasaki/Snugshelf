using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Kinds.Video;

/// <summary>
/// <c>item/{id}</c> of a movie (VIEWS.md 8.2, 8.4 "Movie detail"): <c>detailHeader</c>, <c>actionBar</c> (play or
/// resume, trailer, watched, top shelf, to-watch shelf, recommend, review, keep), <c>versionPicker</c>, <c>castRow</c>,
/// the image gallery, the reviews and the similar titles. Sources: <c>getItem</c>, <c>getItemExtras</c>, <c>listItemReviews</c>,
/// <c>getSimilarItems</c>.
/// </summary>
public sealed class MovieViewBuilder(VideoSections video, SimilarSection similar) : IItemViewBuilder
{
    public bool CanBuild(ItemKind kind) => kind == ItemKind.Movie;

    public async Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, item) = (request.View, request.Item);
        var extras = await video.ExtrasAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var (reviewButton, reviewSections) = await video.ReviewsAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var actions = new VideoActions(
            PlayItemId: item.Versions.Count > 0 ? item.Id : null,
            Resume: VideoSections.Resumable(item),
            Trailer: await video.TrailerAsync(extras, cancellationToken).ConfigureAwait(false),
            Favorite: true,
            Watchlist: true,
            Recommend: VideoSections.Recommendable(item),
            Review: reviewButton);
        List<ViewSection?> sections =
        [
            video.Header(item),
            video.Actions(view, item, actions),
            video.Versions(view, item),
            video.Cast(view, item),
            video.Gallery(view, item.Id, extras),
            .. reviewSections,
            await similar.BuildAsync(view, item.Id, cancellationToken).ConfigureAwait(false),
        ];
        return await video.DocumentAsync(view, item, [.. sections.OfType<ViewSection>()], cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>item/{id}</c> of a show (VIEWS.md 8.2): <c>detailHeader</c>, <c>actionBar</c> playing or resuming the episode
/// <c>getPlayTarget</c> picks, <c>seasonPicker</c> opened at the season of the last played episode (else the season of
/// the play target, else the first), the <c>episodeList</c> of that season, <c>castRow</c>, the image gallery and the
/// reviews. Sources: <c>getItem</c>, <c>getItemChildren</c>, <c>getPlayTarget</c>, <c>getItemExtras</c>,
/// <c>listItemReviews</c>.
/// </summary>
public sealed class ShowViewBuilder(VideoSections video, ItemService items, IServerTexts texts) : IItemViewBuilder
{
    public bool CanBuild(ItemKind kind) => kind == ItemKind.Show;

    public async Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, item) = (request.View, request.Item);
        var extras = await video.ExtrasAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var (reviewButton, reviewSections) = await video.ReviewsAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var target = await video.PlayTargetAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var actions = new VideoActions(
            PlayItemId: target?.ItemId,
            Resume: target?.Resume ?? false,
            Trailer: await video.TrailerAsync(extras, cancellationToken).ConfigureAwait(false),
            Favorite: true,
            Watchlist: true,
            Recommend: VideoSections.Recommendable(item),
            Review: reviewButton);

        var seasons = await video.ChildrenAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var selected = await SelectedSeasonAsync(view, item.Id, seasons, target?.ItemId, cancellationToken).ConfigureAwait(false);
        List<ViewSection?> sections =
        [
            video.Header(item),
            video.Actions(view, item, actions),
            selected is null ? null : SeasonPicker(view, item, seasons, selected),
            selected is null ? null : await video.EpisodesAsync(view, selected, seasonTitle: true, cancellationToken).ConfigureAwait(false),
            video.Cast(view, item),
            video.Gallery(view, item.Id, extras),
            .. reviewSections,
        ];
        return await video.DocumentAsync(view, item, [.. sections.OfType<ViewSection>()], cancellationToken).ConfigureAwait(false);
    }

    private async Task<ItemCard?> SelectedSeasonAsync(ViewRequest view, Guid showId, IReadOnlyList<ItemCard> seasons, Guid? target,
        CancellationToken cancellationToken)
    {
        if (seasons.Count == 0)
            return null;
        var last = await video.LastPlayedSeasonAsync(view, showId, cancellationToken).ConfigureAwait(false);
        if (seasons.FirstOrDefault(s => s.Id == last) is { } played)
            return played;
        var targetSeason = target is { } episode ? (await items.GetAsync(view.Viewer, episode, cancellationToken).ConfigureAwait(false))?.ParentId : null;
        return seasons.FirstOrDefault(s => s.Id == targetSeason) ?? seasons[0];
    }

    /// <summary><c>seasonPicker</c> with the props of its <c>tabs</c> fallback: one tab per season opening the season's view.</summary>
    private ViewSection SeasonPicker(ViewRequest view, ItemView show, IReadOnlyList<ItemCard> seasons, ItemCard selected)
    {
        var tabs = new JsonArray([.. seasons.Select(s => (JsonNode)new JsonObject
        {
            ["key"] = s.Id.ToString(),
            ["label"] = s.Title,
            ["route"] = $"item/{s.Id}",
        })]);
        return ViewBlocks.Section(
            VideoSections.SeasonsSection,
            new Block { Type = "seasonPicker", V = 1, Props = ValueMap.Of(("selected", selected.Id.ToString()), ("tabs", tabs)) },
            title: texts.Format(view.Language, TextKeys.ViewItemsSeasons),
            staleOn: [$"{ClientEventTypes.LibraryChanged}:{show.LibraryId}"]);
    }
}

/// <summary>
/// <c>item/{id}</c> of a season (VIEWS.md 8.2): <c>detailHeader</c>, <c>actionBar</c> (play or resume the episode
/// <c>getPlayTarget</c> picks, watched) and the season's <c>episodeList</c>. Sources: <c>getItem</c>,
/// <c>getPlayTarget</c>, <c>getItemChildren</c>.
/// </summary>
public sealed class SeasonViewBuilder(VideoSections video, ItemService items) : IItemViewBuilder
{
    public bool CanBuild(ItemKind kind) => kind == ItemKind.Season;

    public async Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, item) = (request.View, request.Item);
        var target = await video.PlayTargetAsync(view, item.Id, cancellationToken).ConfigureAwait(false);
        var card = (await items.CardsAsync(view.Viewer, [item.Id], cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        List<ViewSection?> sections =
        [
            video.Header(item),
            video.Actions(view, item, new VideoActions(PlayItemId: target?.ItemId, Resume: target?.Resume ?? false)),
            card is null ? null : await video.EpisodesAsync(view, card, seasonTitle: false, cancellationToken).ConfigureAwait(false),
        ];
        return await video.DocumentAsync(view, item, [.. sections.OfType<ViewSection>()], cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>item/{id}</c> of an episode or a clip (VIEWS.md 8.2): <c>detailHeader</c> with the episode code, <c>actionBar</c>
/// (play or resume, watched, keep) and <c>versionPicker</c>. Source: <c>getItem</c>.
/// </summary>
public sealed class EpisodeViewBuilder(VideoSections video) : IItemViewBuilder
{
    public bool CanBuild(ItemKind kind) => kind is ItemKind.Episode or ItemKind.Clip;

    public async Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, item) = (request.View, request.Item);
        var actions = new VideoActions(PlayItemId: item.Versions.Count > 0 ? item.Id : null, Resume: VideoSections.Resumable(item),
            Favorite: item.Kind == ItemKind.Clip);
        List<ViewSection?> sections =
        [
            video.Header(item, subtitle: item.Kind == ItemKind.Episode),
            video.Actions(view, item, actions),
            video.Versions(view, item),
        ];
        return await video.DocumentAsync(view, item, [.. sections.OfType<ViewSection>()], cancellationToken).ConfigureAwait(false);
    }
}
