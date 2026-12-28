using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes.Items;

namespace Snugshelf.Server.Views.Sections;

/// <summary>
/// One item page (VIEWS.md 8.2 "item/{id}", 8.4), free of library type terms. Every source is the operation the WebUI
/// detail page uses (<c>getItem</c>, <c>getItemChildren</c>, <c>getItemExtras</c>, <c>listItemReviews</c>,
/// <c>getSimilarItems</c>), every section is marked <see cref="ViewAnnotation.HostBuilt"/>.
/// </summary>
internal sealed partial class ItemPage : IItemPage
{
    public const string HeaderSection = "header";
    public const string ActionsSection = "actions";
    public const string VersionsSection = "versions";
    public const string CastSection = "cast";
    public const string GallerySection = "gallery";
    public const string SimilarSection = "similar";

    /// <summary>What extras and similar titles together may take, inside the limit of an addon view call.</summary>
    public static readonly TimeSpan CatalogueBudget = TimeSpan.FromSeconds(3);

    private readonly ItemPageServices _services;
    private readonly ViewRequest _request;
    private readonly ItemView _item;
    private readonly CancellationToken _cancellationToken;
    private readonly long _opened;
    private readonly Lazy<Task<PlayTargetResult>> _target;
    private readonly Lazy<Task<IReadOnlyList<ItemCard>?>> _children;
    private readonly Lazy<Task<ItemReviewList?>> _reviews;
    private readonly Lazy<Task<ItemExtrasView>> _extras;
    private readonly Lazy<Task<IReadOnlyList<ItemCard>>> _similar;

    public ItemPage(ItemPageServices services, ItemViewRequest request, CancellationToken cancellationToken)
    {
        _services = services;
        (_request, _item) = (request.View, request.Item);
        _cancellationToken = cancellationToken;
        _opened = services.Time.GetTimestamp();
        _target = new(() => services.Items.PlayTargetAsync(_request.Viewer, _item.Id, cancellationToken));
        _children = new(() => CardsBelowAsync(_item.Id, cancellationToken));
        _reviews = new(() => services.Social.ReviewsAsync(_request, _item.Id, cancellationToken));
        _extras = new(() => WithinBudgetAsync(
            async token => await services.Extras.GetAsync(_request.Viewer, _item.Id, token).ConfigureAwait(false) ?? ItemExtrasView.Empty,
            ItemExtrasView.Empty));
        _similar = new(() => WithinBudgetAsync<IReadOnlyList<ItemCard>>(
            async token => (await services.Similar.GetAsync(_request.Viewer, _item.Id, token).ConfigureAwait(false)).Value ?? [],
            []));
        Item = new ItemSummary(_item.Id, _item.LibraryId, _item.Kind.Value, _item.Title, _item.Year, [.. _item.Images.Select(i => i.Id)]);
    }

    public ItemSummary Item { get; }

    public async Task<ItemPlayTarget> GetPlayTargetAsync(CancellationToken cancellationToken)
    {
        var result = await _target.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new ItemPlayTarget
        {
            ItemId = result.Target?.ItemId,
            Resume = result.Target?.Resume ?? false,
            OpenChildId = result.Target?.OpenSeasonId ?? result.OpenSeasonId,
            GroupNumber = result.Target?.SeasonNumber,
            EntryNumber = result.Target?.EpisodeNumber,
        };
    }

    public async Task<IReadOnlyList<ItemSummary>> GetChildrenAsync(CancellationToken cancellationToken)
    {
        if (await _children.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is not { Count: > 0 } cards)
            return [];
        var ids = cards.Select(c => c.Id).ToList();
        await using var db = await _services.Contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var images = (await db.ItemImages.AsNoTracking().Where(m => ids.Contains(m.ItemId)).OrderBy(m => m.Kind).ThenBy(m => m.Id)
                .Select(m => new { m.ItemId, m.Id }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToLookup(m => m.ItemId, m => m.Id);
        return [.. cards.Select(c => new ItemSummary(c.Id, c.LibraryId, c.Kind.Value, c.Title, c.Year, [.. images[c.Id]]))];
    }

    public async Task<ViewSection> HeaderAsync(ItemHeaderOptions? options, CancellationToken cancellationToken)
    {
        var target = (await _target.Value.WaitAsync(cancellationToken).ConfigureAwait(false)).Target;
        var props = new List<KeyValuePair<string, PropValue>> { new("title", PropValue.Bind("title")) };
        if (options?.Subtitle is { } subtitle)
            props.Add(new("subtitle", subtitle));
        props.Add(new("meta", PropValue.Bind("labels.meta")));
        props.Add(new("overview", PropValue.Bind("summary")));
        props.Add(new("poster", PropValue.Bind("view.poster")));
        if (target is not null && PlayTargetRules.Progress(target) is { } progress)
            props.Add(new("progress", progress));
        if (options?.Caption is { } caption)
            props.Add(new("caption", caption));
        return ViewBlocks.Section(
            HeaderSection,
            new Block { Type = "detailHeader", V = 1, Props = new ValueMap(props) },
            data: _services.Models.Single("ItemView", _item, SourceLink.For("getItem", $"items/{_item.Id}")),
            staleOn: [$"{ClientEventTypes.Item}:{_item.Id}"]).HostBuilt();
    }

    public Task<ViewSection?> VersionsAsync(ItemSectionOptions? options, CancellationToken cancellationToken)
    {
        if (_item.Versions.Count < 2)
            return Task.FromResult<ViewSection?>(null);
        var versions = new JsonArray([.. _item.Versions.Select((v, i) => (JsonNode)new JsonObject { ["value"] = v.Id.ToString(), ["label"] = VersionLabel(v, i + 1) })]);
        var picker = new Block
        {
            Type = "versionPicker",
            V = 1,
            Props = ValueMap.Of(
                ("name", "mediaVersionId"),
                ("label", Text(TextKeys.ViewItemsVersion)),
                ("options", versions),
                ("value", _item.Versions[0].Id.ToString())),
        };
        return Task.FromResult<ViewSection?>(
            ViewBlocks.Section(options?.Id ?? VersionsSection, picker, title: options?.Title, staleOn: [$"{ClientEventTypes.Item}:{_item.Id}"]).HostBuilt());
    }

    public Task<ViewSection?> CastAsync(ItemSectionOptions? options, CancellationToken cancellationToken) =>
        Task.FromResult(_item.Credits is { Count: > 0 } credits
            ? ViewBlocks.Section(
                options?.Id ?? CastSection,
                new Block { Type = "castRow", V = 1 },
                title: options?.Title ?? Text(TextKeys.ViewItemsCast),
                data: _services.Models.List("ItemCreditView", credits, SourceLink.For("getItem", $"items/{_item.Id}"))).HostBuilt()
            : null);

    public async Task<ViewSection?> GalleryAsync(ItemSectionOptions? options, CancellationToken cancellationToken)
    {
        if ((await _extras.Value.WaitAsync(cancellationToken).ConfigureAwait(false)).Gallery is not { Count: > 0 } gallery)
            return null;
        var image = new Block
        {
            Type = "image",
            V = 1,
            Props = ValueMap.Of(("url", PropValue.Bind("thumbUrl")), ("aspect", "16:9")),
            A11y = new BlockA11y { Decorative = true },
        };
        return ViewBlocks.Section(
            options?.Id ?? GallerySection,
            ViewBlocks.ListOf("hubRow", image),
            title: options?.Title ?? Text(TextKeys.ViewItemsGallery),
            data: _services.Models.List("DiscoverImageView", gallery, SourceLink.For("getItemExtras", $"items/{_item.Id}/extras"))).HostBuilt();
    }

    public async Task<IReadOnlyList<ViewSection>> ReviewsAsync(string? title, CancellationToken cancellationToken)
    {
        if (await _reviews.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is not { } list)
            return [];
        return [.. _services.Social.ReviewSections(_request, _item.Id, list)
            .Select(s => (title is not null && s.Id == SocialSections.ReviewsSection ? ViewAnnotations.CopyFrom(s with { Title = title }, s) : s).HostBuilt())];
    }

    public async Task<ViewSection?> SimilarAsync(ItemSectionOptions? options, CancellationToken cancellationToken)
    {
        if (await _similar.Value.WaitAsync(cancellationToken).ConfigureAwait(false) is not { Count: > 0 } cards)
            return null;
        return ViewBlocks.Section(
            options?.Id ?? SimilarSection,
            ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard()),
            title: options?.Title ?? Text(TextKeys.ViewItemsSimilar),
            data: _services.Models.List("ItemCard", cards, SourceLink.For("getSimilarItems", $"items/{_item.Id}/similar")),
            staleOn: [ClientEventTypes.LibraryChanged, ClientEventTypes.ItemState]).HostBuilt();
    }

    public async Task<ViewSection?> ChildrenAsync(ItemChildrenOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var own = options.ParentId == _item.Id;
        // An admin may open a removed item; its page offers no children.
        if (own && _item.RemovedAt is not null)
            return null;
        if (await (own ? _children.Value.WaitAsync(cancellationToken) : CardsBelowAsync(options.ParentId, cancellationToken)).ConfigureAwait(false) is not { } cards)
            return null;
        return ViewBlocks.Section(
            options.SectionId,
            ViewBlocks.ListOf(options.BlockType, ViewBlocks.ItemCard(options.CardStyle,
                ValueMap.Of(("progress", PropValue.Bind("view.progress")), ("watched", PropValue.Bind("userState.watched"))))),
            title: options.Title,
            data: _services.Models.List("ItemCard", cards, SourceLink.For("getItemChildren", $"items/{options.ParentId}/children")),
            staleOn: [ClientEventTypes.ItemState, $"{ClientEventTypes.LibraryChanged}:{(cards.Count > 0 ? cards[0].LibraryId : _item.LibraryId)}"]).HostBuilt();
    }

    public async Task<ViewDocument> DocumentAsync(IReadOnlyList<ViewSection?> sections, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var document = _request.Document(_item.Title, ViewKind.Page, [.. sections.OfType<ViewSection>()]);
        var backdrop = _item.Images.FirstOrDefault(i => i.Kind == ImageKind.Backdrop);
        if (backdrop is null || !(await _services.Settings.PresentationAsync(cancellationToken).ConfigureAwait(false)).BackdropEnabled)
            return document;
        return document with { Appearance = document.Appearance with { Backdrop = new ViewImage { Url = backdrop.Url } } };
    }

    /// <summary><c>null</c> for an item the viewer cannot see.</summary>
    private async Task<IReadOnlyList<ItemCard>?> CardsBelowAsync(Guid parentId, CancellationToken cancellationToken) =>
        (await _services.Items.ChildrenAsync(_request.Viewer, parentId, includeRemoved: false, updatedSince: null, cancellationToken).ConfigureAwait(false)).Value;

    /// <summary>
    /// Runs <paramref name="read"/> until the budget of the page is used up and answers <paramref name="none"/> then. Only
    /// this viewer's read ends; a provider call it waits for runs on in the shared caches.
    /// </summary>
    private async Task<T> WithinBudgetAsync<T>(Func<CancellationToken, Task<T>> read, T none)
    {
        var left = CatalogueBudget - _services.Time.GetElapsedTime(_opened);
        using var budget = new CancellationTokenSource(left > TimeSpan.Zero ? left : TimeSpan.Zero, _services.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken, budget.Token);
        try
        {
            return await read(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_cancellationToken.IsCancellationRequested)
        {
            return none;
        }
    }

    private string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => _services.Texts.Format(_request.Language, key, arguments);
}
