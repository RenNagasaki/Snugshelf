using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Video;

/// <summary><c>item/{id}</c> of a movie (VIEWS.md 8.2, 8.4 "Movie detail").</summary>
internal sealed class MovieView(IItemSections items) : IViewContributor
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        if (await items.OpenAsync(request, cancellationToken).ConfigureAwait(false) is not { } page)
            return null;
        // Started first and awaited last, so the catalogue provider answers while the database is read.
        var gallery = page.GalleryAsync(null, cancellationToken);
        var similar = page.SimilarAsync(null, cancellationToken);
        var header = await page.HeaderAsync(null, cancellationToken).ConfigureAwait(false);
        var versions = await page.VersionsAsync(null, cancellationToken).ConfigureAwait(false);
        var cast = await page.CastAsync(null, cancellationToken).ConfigureAwait(false);
        var reviews = await page.ReviewsAsync(null, cancellationToken).ConfigureAwait(false);
        var actions = await page.ActionsAsync(TitleActions.All, cancellationToken).ConfigureAwait(false);
        return await page.DocumentAsync(
            [header, actions, versions, cast, await gallery.ConfigureAwait(false), .. reviews, await similar.ConfigureAwait(false)],
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary><c>item/{id}</c> of a show (VIEWS.md 8.2): the season picker opens at the child the play target names, else at the first season.</summary>
internal sealed class ShowView(IItemSections items, IAddonTexts texts) : IViewContributor
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        if (await items.OpenAsync(request, cancellationToken).ConfigureAwait(false) is not { } page)
            return null;
        // Started first and awaited last, so the catalogue provider answers while the database is read.
        var gallery = page.GalleryAsync(null, cancellationToken);
        var target = await page.GetPlayTargetAsync(cancellationToken).ConfigureAwait(false);
        var caption = target is { GroupNumber: { } season, EntryNumber: { } episode }
            ? texts.Format(request.Language, VideoViewTexts.TargetSeasonEpisode, new Dictionary<string, object?> { ["season"] = season, ["episode"] = episode })
            : null;
        var header = await page.HeaderAsync(new ItemHeaderOptions { Caption = caption }, cancellationToken).ConfigureAwait(false);
        var seasons = await page.GetChildrenAsync(cancellationToken).ConfigureAwait(false);
        var selected = seasons.FirstOrDefault(s => s.Id == target.OpenChildId) ?? seasons.FirstOrDefault();
        var episodes = selected is null
            ? null
            : await page.ChildrenAsync(EpisodeList.Of(selected.Id, selected.Title), cancellationToken).ConfigureAwait(false);
        var cast = await page.CastAsync(null, cancellationToken).ConfigureAwait(false);
        var reviews = await page.ReviewsAsync(null, cancellationToken).ConfigureAwait(false);
        var actions = await page.ActionsAsync(TitleActions.All, cancellationToken).ConfigureAwait(false);
        return await page.DocumentAsync(
            [
                header, actions, selected is null ? null : SeasonPicker(request.Language, page.Item, seasons, selected), episodes, cast,
                await gallery.ConfigureAwait(false), .. reviews,
            ],
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Carries the props of its <c>tabs</c> fallback: one tab per season opening the season's view.</summary>
    private ViewSection SeasonPicker(string language, ItemSummary show, IReadOnlyList<ItemSummary> seasons, ItemSummary selected)
    {
        var tabs = new JsonArray([.. seasons.Select(s => (JsonNode)new JsonObject
        {
            ["key"] = s.Id.ToString(),
            ["label"] = s.Title,
            ["route"] = $"item/{s.Id}",
        })]);
        return new ViewSection
        {
            Id = "seasons",
            Title = texts.Format(language, VideoViewTexts.Seasons),
            Block = new Block { Type = "seasonPicker", V = 1, Props = ValueMap.Of(("selected", selected.Id.ToString()), ("tabs", tabs)) },
            StaleOn = [$"library-changed:{show.LibraryId}"],
            A11y = new SectionA11y { Heading = 2 },
        };
    }
}

/// <summary><c>item/{id}</c> of a season (VIEWS.md 8.2).</summary>
internal sealed class SeasonView(IItemSections items, IAddonTexts texts) : IViewContributor
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        if (await items.OpenAsync(request, cancellationToken).ConfigureAwait(false) is not { } page)
            return null;
        var target = await page.GetPlayTargetAsync(cancellationToken).ConfigureAwait(false);
        var caption = target.EntryNumber is { } episode
            ? texts.Format(request.Language, VideoViewTexts.TargetEpisode, new Dictionary<string, object?> { ["episode"] = episode })
            : null;
        return await page.DocumentAsync(
            [
                await page.HeaderAsync(new ItemHeaderOptions { Caption = caption }, cancellationToken).ConfigureAwait(false),
                await page.ActionsAsync(new ItemActionOptions { Play = true }, cancellationToken).ConfigureAwait(false),
                await page.ChildrenAsync(EpisodeList.Of(page.Item.Id, texts.Format(request.Language, VideoViewTexts.Episodes)), cancellationToken).ConfigureAwait(false),
            ],
            cancellationToken).ConfigureAwait(false);
    }
}

/// <summary><c>item/{id}</c> of an episode or a clip (VIEWS.md 8.2); only a clip has the top shelf action.</summary>
internal sealed class EpisodeView(IItemSections items) : IViewContributor
{
    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        if (await items.OpenAsync(request, cancellationToken).ConfigureAwait(false) is not { } page)
            return null;
        var header = new ItemHeaderOptions { Subtitle = page.Item.Kind == VideoKinds.Episode ? PropValue.Bind("labels.subtitle") : null };
        return await page.DocumentAsync(
            [
                await page.HeaderAsync(header, cancellationToken).ConfigureAwait(false),
                await page.ActionsAsync(new ItemActionOptions { Play = true, Favorite = page.Item.Kind == VideoKinds.Clip }, cancellationToken).ConfigureAwait(false),
                await page.VersionsAsync(null, cancellationToken).ConfigureAwait(false),
            ],
            cancellationToken).ConfigureAwait(false);
    }
}

internal static class TitleActions
{
    public static ItemActionOptions All { get; } =
        new() { Play = true, Trailer = true, Favorite = true, Watchlist = true, Recommend = true, Review = true };
}

internal static class EpisodeList
{
    public static ItemChildrenOptions Of(Guid seasonId, string title) =>
        new() { ParentId = seasonId, SectionId = "episodes", Title = title, BlockType = "episodeList", CardStyle = "landscape" };
}
