using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Streaming.Progress;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>A <c>posterGrid</c> section over one <c>listItems</c> filter, sorted by title, with cursor paging.</summary>
public sealed class ItemGridSections(ItemService items, ViewModels models)
{
    public async Task<ViewSection> GridAsync(ViewRequest request, string sectionId, ItemQuery filter, (string Name, object? Value) parameter, Block? empty,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(filter);
        var limit = ViewResolver.MaxInlineEntries;
        var page = (await items.ListAsync(request.Viewer, filter with { Limit = limit, Sort = ItemSort.Title }, cancellationToken).ConfigureAwait(false)).Value;
        var path = SourceLink.WithQuery("items", SourceLink.Query(parameter, ("sort", "title"), ("limit", limit)));
        var next = page?.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;
        return ViewBlocks.Section(
            sectionId,
            ViewBlocks.ListOf("posterGrid", ViewBlocks.ItemCard(extra: ValueMap.Of(("watched", PropValue.Bind("userState.watched"))))),
            data: models.List("ItemCard", page?.Items ?? [], SourceLink.For("listItems", path, next)),
            staleOn: [ClientEventTypes.ItemState, ClientEventTypes.LibraryChanged],
            empty: empty);
    }
}

/// <summary>
/// <c>watchlist</c> (VIEWS.md 8.2): the to-watch shelf, library titles (<c>listItems?watchlist=true</c>) as a
/// <c>posterGrid</c> and the titles not on the shelf yet (<c>listWishes</c>, quality state under the store policy) as a
/// second grid opening their Discover page.
/// </summary>
public sealed class WatchlistViewRoute(ItemGridSections grids, DiscoverService discover, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string ItemsSection = "items";
    public const string WishesSection = "wishes";

    public string Pattern => "watchlist";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var empty = ViewBlocks.EmptyState(texts.Format(language, TextKeys.CommonEmptyShelf), texts.Format(language, TextKeys.ViewItemsWatchlistText));
        var shelf = await grids.GridAsync(request, ItemsSection, new ItemQuery(null, null, null, null, null, false, null, null, Watchlist: true),
            ("watchlist", true), empty, cancellationToken).ConfigureAwait(false);
        var wishes = await discover.WishesAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var wishGrid = ViewBlocks.Section(
            WishesSection,
            ViewBlocks.ListOf("posterGrid", ViewBlocks.ItemCard()),
            title: texts.Format(language, TextKeys.ViewItemsWishes),
            data: models.List("DiscoverEntry", wishes, SourceLink.For("listWishes", "discover/watchlist")),
            staleOn: [ClientEventTypes.ItemState, ClientEventTypes.RequestChanged]);
        return request.Document(texts.Format(language, TextKeys.ViewItemsWatchlist), ViewKind.Page, [shelf, wishGrid], [ViewBlocks.SearchButton(texts, language)]);
    }
}

/// <summary><c>favorites</c> (VIEWS.md 8.2): the top shelf as a <c>posterGrid</c> over <c>listItems?favorite=true</c>.</summary>
public sealed class FavoritesViewRoute(ItemGridSections grids, IServerTexts texts) : IViewRoute
{
    public const string ItemsSection = "items";

    public string Pattern => "favorites";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var empty = ViewBlocks.EmptyState(texts.Format(language, TextKeys.CommonEmptyShelf), texts.Format(language, TextKeys.ViewItemsFavoritesText));
        var shelf = await grids.GridAsync(request, ItemsSection, new ItemQuery(null, null, null, null, null, false, null, null, Favorite: true),
            ("favorite", true), empty, cancellationToken).ConfigureAwait(false);
        return request.Document(texts.Format(language, TextKeys.ViewItemsFavorite), ViewKind.Page, [shelf], [ViewBlocks.SearchButton(texts, language)]);
    }
}

/// <summary>
/// <c>keeps</c> (VIEWS.md 8.2): the own keep marks with their end (<c>listMyKeeps</c>), each opening its title and
/// with "stop keeping" (<c>unkeepItem</c> on the entry's <c>view.actions.unkeep</c>).
/// </summary>
public sealed class KeepsViewRoute(CleanupQueries queries, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string KeepsSection = "keeps";

    public string Pattern => "keeps";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var marks = await queries.ListOwnKeepsAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var unkeep = ViewBlocks.Button(
            texts.Format(language, TextKeys.ViewItemsUnkeep),
            EntryActions.Call(EnrichedModels.KeepMarkView, ModelActions.Unkeep, new RefreshThen { Sections = [KeepsSection] }),
            style: "secondary");
        var row = new Block
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", "horizontal")),
            Children =
            [
                new Block
                {
                    Type = "stack",
                    V = 1,
                    Props = ValueMap.Of(("axis", "vertical")),
                    Children = [ViewBlocks.Text(PropValue.Bind("title")), ViewBlocks.Text(PropValue.Bind("labels.expiresAt"), "secondary")],
                    Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
                },
                unkeep,
            ],
        };
        var section = ViewBlocks.Section(
            KeepsSection,
            ViewBlocks.ListOf("list", row),
            data: models.List(EnrichedModels.KeepMarkView, marks, SourceLink.For("listMyKeeps", "users/me/keeps")),
            staleOn: [ClientEventTypes.CleanupCandidate, ClientEventTypes.ItemState],
            empty: ViewBlocks.EmptyState(texts.Format(language, TextKeys.ViewItemsKeepsEmpty)));
        return request.Document(texts.Format(language, TextKeys.ViewItemsKeepsTitle), ViewKind.Page, [section]);
    }
}

/// <summary><c>history</c> (VIEWS.md 8.2): the own play events, newest first, as <c>historyRow</c>s over <c>getMyHistory</c> with cursor paging.</summary>
public sealed class HistoryViewRoute(ItemService items, IPlayHistory history, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string HistorySection = "history";

    public string Pattern => "history";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var limit = HistoryEndpoints.DefaultLimit;
        var origins = PlayHistory.ParseOrigins(null)!;
        var page = await HistoryEndpoints.PageAsync(request.Viewer, items, history, origins, null, limit, cancellationToken).ConfigureAwait(false);
        var path = SourceLink.WithQuery("users/me/history", SourceLink.Query(("limit", limit)));
        var next = page?.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;
        var row = new Block
        {
            Type = "historyRow",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("item.title")), ("subtitle", PropValue.Bind("item.labels.subtitle")), ("time", PropValue.Bind("labels.relative"))),
            Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
        };
        var section = ViewBlocks.Section(
            HistorySection,
            ViewBlocks.ListOf("list", row),
            data: models.List("HistoryEntry", page?.Items ?? [], SourceLink.For("getMyHistory", path, next)),
            staleOn: [ClientEventTypes.Progress, ClientEventTypes.ItemState],
            empty: ViewBlocks.EmptyState(texts.Format(language, TextKeys.ViewItemsHistoryEmpty)));
        return request.Document(texts.Format(language, TextKeys.ViewItemsHistoryTitle), ViewKind.Page, [section]);
    }
}
