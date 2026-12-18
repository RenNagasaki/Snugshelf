using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// <c>collection/{id}</c> (VIEWS.md 8.2): <c>detailHeader</c> over <c>getCollection</c> and a <c>posterGrid</c> of the
/// titles the viewer sees over <c>listItems?collectionId=</c>; for a manual or smart collection the viewer may edit, a
/// rename form (<c>updateCollection</c>) and a delete button (<c>deleteCollection</c>); for a manual one also "Take out"
/// under each card (the card's <c>view.actions.removeFromCollection</c>, <c>changeCollectionItems</c>). A collection the
/// viewer cannot see answers 404.
/// </summary>
public sealed class CollectionViewRoute(CollectionService collections, ItemService items, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string HeaderSection = "header";
    public const string GridSection = "grid";
    public const string RenameSection = "rename";
    public const string ActionsSection = "actions";

    public string Pattern => "collection/{id:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = request.Id();
        if ((await collections.GetAsync(request.Viewer, id, null, null, 1, cancellationToken).ConfigureAwait(false)).Value is not { } found)
            return null;
        var collection = found.Collection;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        string[] staleOn = collection.LibraryId is { } libraryId ? [$"{ClientEventTypes.LibraryChanged}:{libraryId}", ClientEventTypes.ItemState] : [ClientEventTypes.ItemState];

        var limit = Resolution.ViewResolver.MaxInlineEntries;
        var page = (await items.ListAsync(request.Viewer, new ItemQuery(null, null, null, null, null, false, null, limit, CollectionId: id), cancellationToken)
            .ConfigureAwait(false)).Value;
        var path = SourceLink.WithQuery("items", SourceLink.Query(("collectionId", id), ("limit", limit)));
        var next = page?.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;
        var name = new Dictionary<string, object?> { ["name"] = collection.Name };
        var editable = collection.CanEdit && collection.Kind != CollectionKind.Provider;
        var card = ViewBlocks.ItemCard(extra: ValueMap.Of(("watched", PropValue.Bind("userState.watched"))));
        if (editable && collection.Kind == CollectionKind.Manual)
        {
            var remove = ViewBlocks.Button(Text(TextKeys.BrowseCollectionRemove),
                EntryActions.Call(EnrichedModels.ItemCard, ModelActions.RemoveFromCollection, new RefreshThen { Sections = [HeaderSection, GridSection] }, null, "remove"),
                style: "plain");
            card = new Block { Type = "stack", V = 1, Props = ValueMap.Of(("axis", "vertical")), Children = [card, remove] };
        }

        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(
                HeaderSection,
                new Block
                {
                    Type = "detailHeader",
                    V = 1,
                    Props = ValueMap.Of(("title", PropValue.Bind("name")), ("meta", PropValue.Bind("labels.subtitle")), ("poster", PropValue.Bind("view.poster"))),
                },
                data: models.Single("CollectionView", collection, SourceLink.For("getCollection", $"collections/{id}")),
                staleOn: staleOn),
            ViewBlocks.Section(
                GridSection,
                ViewBlocks.ListOf("posterGrid", card),
                title: texts.Format(language, TextKeys.BrowseCollectionTitles, name),
                data: models.List(EnrichedModels.ItemCard, page?.Items ?? [], SourceLink.For("listItems", path, next)),
                staleOn: staleOn,
                empty: ViewBlocks.EmptyState(Text(TextKeys.BrowseCollectionEmpty))),
        };

        if (editable)
        {
            var url = SourceLink.Api($"collections/{id}");
            var rename = FormBlocks.Form(
                [FormBlocks.Field("textField", new FieldProps { Name = "name", Label = Text(TextKeys.BrowseCollectionsName), Required = true, MaxLength = 300 })],
                new JsonObject { ["name"] = collection.Name },
                new SubmitAction { Operation = "updateCollection", Method = "PATCH", Url = url, Then = new RefreshThen { Sections = [HeaderSection, GridSection] } })
                with { A11y = new BlockA11y { Label = Text(TextKeys.BrowseCollectionSave) } };
            sections.Add(ViewBlocks.Section(RenameSection, rename));
            var delete = new CallAction
            {
                Operation = "deleteCollection",
                Method = "DELETE",
                Url = url,
                Confirm = new ActionConfirm
                {
                    Title = Text(TextKeys.BrowseCollectionDelete),
                    Message = texts.Format(language, TextKeys.BrowseCollectionDeleteQuestion, name),
                    ConfirmLabel = Text(TextKeys.BrowseCollectionDeleteConfirm),
                    Destructive = true,
                },
                Then = new BackThen(),
            };
            sections.Add(ViewBlocks.Section(ActionsSection,
                new Block { Type = "actionBar", V = 1, Children = [ViewBlocks.Button(Text(TextKeys.BrowseCollectionDelete), delete, icon: "delete", style: "destructive")] }));
        }
        return request.Document(collection.Name, ViewKind.Page, sections);
    }
}
