using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// The core item view for kinds without a view of their own (or whose addon is not available, decision 5), free of
/// library type terms: a <c>detailHeader</c> over <c>getItem</c>, a play button with the kind's engine for a playable
/// role with a media version and, for a container role, a list of its children over <c>getItemChildren</c> (D165).
/// </summary>
public sealed class DefaultItemViewBuilder(ItemService items, ViewModels models, IServerTexts texts, IItemKinds kinds) : ItemViewContributor
{
    public override async Task<ViewDocument?> BuildAsync(ItemViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, item) = (request.View, request.Item);
        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(
                "header",
                new Block
                {
                    Type = "detailHeader",
                    V = 1,
                    Props = ValueMap.Of(
                        ("title", PropValue.Bind("title")),
                        ("meta", PropValue.Bind("labels.meta")),
                        ("overview", PropValue.Bind("summary")),
                        ("poster", PropValue.Bind("view.poster")),
                        ("backdrop", PropValue.Bind("view.backdrop"))),
                },
                data: models.Single("ItemView", item, SourceLink.For("getItem", $"items/{item.Id}")),
                staleOn: [$"{ClientEventTypes.Item}:{item.Id}"]),
        };
        var descriptor = kinds.Describe(item.Kind);
        var role = descriptor?.Role;
        if (role?.IsPlayable() == true && descriptor?.Engine is { } engine && item.Versions.Count > 0)
        {
            var play = ViewBlocks.Button(
                texts.Format(view.Language, TextKeys.ViewPlay),
                new EngineAction { Engine = engine, Params = ValueMap.Of(("itemId", item.Id.ToString()), ("resume", false)) },
                icon: "play",
                style: "primary");
            sections.Add(ViewBlocks.Section(
                "actions",
                new Block { Type = "actionBar", V = 1, Children = [play] },
                staleOn: [$"{ClientEventTypes.ItemState}:{item.Id}"],
                focus: SectionFocus.Initial));
        }

        var children = role?.IsContainer() == true
            ? await items.ChildrenAsync(view.Viewer, item.Id, includeRemoved: false, updatedSince: null, cancellationToken).ConfigureAwait(false)
            : null;
        if (children?.Value is { Count: > 0 } cards)
        {
            sections.Add(ViewBlocks.Section(
                "children",
                ViewBlocks.ListOf("list", ViewBlocks.ItemCard()),
                title: texts.Format(view.Language, TextKeys.ViewChildren),
                data: models.List("ItemCard", cards, SourceLink.For("getItemChildren", $"items/{item.Id}/children")),
                staleOn: [ClientEventTypes.ItemState, $"{ClientEventTypes.LibraryChanged}:{item.LibraryId}"]));
        }

        return view.Document(item.Title, ViewKind.Page, sections);
    }
}

/// <summary>
/// The core library view for types that neither have a view of their own nor are covered by the shelf view, whose own
/// view's addon is not available or that are not registered at this start: one grid of the library's items over <c>listItems</c> (sorted by title, cursor paging), no sub-routes.
/// </summary>
public sealed class DefaultLibraryViewBuilder(ItemService items, ViewModels models, IServerTexts texts) : LibraryViewContributor
{
    public override async Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SubRoute is not null)
            return null;
        var (view, library) = (request.View, request.Library);
        var limit = ViewResolver.MaxInlineEntries;
        var query = new ItemQuery(library.Id, null, null, null, null, false, null, limit);
        var page = (await items.ListAsync(view.Viewer, query, cancellationToken).ConfigureAwait(false)).Value;
        var path = SourceLink.WithQuery("items", SourceLink.Query(("libraryId", library.Id), ("sort", "title"), ("limit", limit)));
        var next = page?.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;
        var grid = ViewBlocks.Section(
            "grid",
            ViewBlocks.ListOf("posterGrid", ViewBlocks.ItemCard()),
            data: models.List("ItemCard", page?.Items ?? [], SourceLink.For("listItems", path, next)),
            staleOn: [$"{ClientEventTypes.LibraryChanged}:{library.Id}", ClientEventTypes.ItemState],
            empty: ViewBlocks.EmptyState(texts.Format(view.Language, TextKeys.CommonEmptyShelf)));
        return view.Document(library.Name, ViewKind.Page, [grid]);
    }
}
