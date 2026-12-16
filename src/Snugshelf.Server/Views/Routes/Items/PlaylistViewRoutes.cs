using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>
/// <c>playlists</c> (VIEWS.md 8.2): the own playlists (<c>listPlaylists</c>) as a list opening <c>playlist/{id}</c>, and
/// a form creating an empty one (<c>createPlaylist</c>).
/// </summary>
public sealed class PlaylistsViewRoute(PlaylistService playlists, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string PlaylistsSection = "playlists";
    public const string CreateSection = "create";

    public string Pattern => "playlists";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var list = await playlists.ListAsync(request.Viewer, cancellationToken).ConfigureAwait(false);
        var card = new Block
        {
            Type = "itemCard",
            V = 1,
            Props = ValueMap.Of(("title", PropValue.Bind("name")), ("subtitle", PropValue.Bind("labels.subtitle")), ("style", "landscape")),
            Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
        };
        var section = ViewBlocks.Section(
            PlaylistsSection,
            ViewBlocks.ListOf("list", card),
            data: models.List("PlaylistSummary", list, SourceLink.For("listPlaylists", "playlists")),
            empty: ViewBlocks.EmptyState(texts.Format(language, TextKeys.ViewItemsPlaylistsEmpty)));
        var create = FormBlocks.Form(
            [FormBlocks.Field("textField", new FieldProps { Name = "name", Label = texts.Format(language, TextKeys.ViewItemsPlaylistName), Required = true })],
            new JsonObject { ["name"] = string.Empty, ["itemIds"] = new JsonArray() },
            new SubmitAction { Operation = "createPlaylist", Method = "POST", Url = SourceLink.Api("playlists"), Then = new RefreshThen { Sections = [PlaylistsSection, CreateSection] } });
        var createSection = ViewBlocks.Section(
            CreateSection,
            ItemForms.Submit(create, texts.Format(language, TextKeys.ViewItemsPlaylistCreate)),
            title: texts.Format(language, TextKeys.ViewItemsPlaylistNew));
        return request.Document(texts.Format(language, TextKeys.ViewItemsPlaylists), ViewKind.Page, [section, createSection]);
    }
}

/// <summary>
/// <c>playlist/{id}</c> (VIEWS.md 8.2): an <c>actionBar</c> playing all entries as a queue or shuffled and deleting the
/// playlist (<c>deletePlaylist</c>), a rename form (<c>renamePlaylist</c> with the version) and the entries as a
/// <c>sortableList</c> of <c>playlistRow</c>s, each with move up and down (<c>reorderPlaylist</c> with the whole new
/// order) and take out (<c>removePlaylistEntry</c>), bound to the entries' <c>view.actions</c> (<c>moveUp</c>,
/// <c>moveDown</c>, <c>remove</c>) over the source <c>getPlaylist</c>. 404 for a foreign or unknown playlist.
/// </summary>
public sealed class PlaylistViewRoute(PlaylistService playlists, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string ActionsSection = "actions";
    public const string RenameSection = "rename";
    public const string EntriesSection = "entries";

    public string Pattern => "playlist/{id:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        if ((await playlists.GetAsync(request.Viewer, request.Id(), cancellationToken).ConfigureAwait(false)).Value is not { } playlist)
            return null;
        var url = SourceLink.Api($"playlists/{playlist.Id}");
        var staleOn = new[] { ClientEventTypes.ItemState, ClientEventTypes.LibraryChanged };

        var buttons = new List<Block>();
        if (playlist.Entries.Count > 0)
        {
            var queue = new JsonArray([.. playlist.Entries.Select(e => (JsonNode)JsonValue.Create(e.Item.Id.ToString()))]);
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistPlayAll),
                new EngineAction { Engine = ViewEngines.VideoPlayer, Params = ValueMap.Of(("itemId", playlist.Entries[0].Item.Id.ToString()), ("queue", queue)) },
                icon: "play", style: "primary"));
            buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistShuffle),
                new EngineAction { Engine = ViewEngines.VideoPlayer, Params = ValueMap.Of(("queue", queue.DeepClone()), ("shuffle", true)) },
                icon: "shuffle"));
        }

        buttons.Add(ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistDelete),
            new CallAction
            {
                Operation = "deletePlaylist",
                Method = "DELETE",
                Url = url,
                Confirm = new ActionConfirm
                {
                    Message = Text(TextKeys.ViewItemsPlaylistDeleteQuestion),
                    ConfirmLabel = Text(TextKeys.ViewItemsPlaylistDeleteConfirm),
                    Destructive = true,
                },
                Then = new ReplaceThen { Route = "playlists" },
            },
            icon: "delete", style: "destructive"));
        var actions = ViewBlocks.Section(ActionsSection, new Block { Type = "actionBar", V = 1, Children = buttons }, staleOn: staleOn, focus: SectionFocus.Initial);

        var rename = FormBlocks.Form(
            [FormBlocks.Field("textField", new FieldProps { Name = "name", Label = Text(TextKeys.ViewItemsPlaylistName), Required = true })],
            new JsonObject { ["name"] = playlist.Name, ["version"] = playlist.Version },
            new SubmitAction { Operation = "renamePlaylist", Method = "PUT", Url = url, Then = new ReplaceThen { Route = request.Route.Value } });
        var renameSection = ViewBlocks.Section(RenameSection, ItemForms.Submit(rename, Text(TextKeys.ViewItemsSave)));

        return request.Document(playlist.Name, ViewKind.Page, [actions, renameSection, Entries(request, playlist)]);
    }

    private ViewSection Entries(ViewRequest request, PlaylistView playlist)
    {
        string Text(string key) => texts.Format(request.Language, key);
        var model = EnrichedModels.PlaylistEntryView;
        var refresh = new RefreshThen { Sections = [EntriesSection, ActionsSection] };
        var row = new Block
        {
            Type = "playlistRow",
            V = 1,
            Children =
            [
                new Block
                {
                    Type = "itemCard",
                    V = 1,
                    Props = ValueMap.Of(
                        ("title", PropValue.Bind("item.title")),
                        ("subtitle", PropValue.Bind("item.labels.subtitle")),
                        ("image", PropValue.Bind("view.poster")),
                        ("progress", PropValue.Bind("view.progress"))),
                    Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
                },
                ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistUp), EntryActions.Call(model, ModelActions.MoveUp, refresh, null, "entryIds"), style: "plain"),
                ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistDown), EntryActions.Call(model, ModelActions.MoveDown, refresh, null, "entryIds"), style: "plain"),
                ViewBlocks.Button(Text(TextKeys.ViewItemsPlaylistRemove), EntryActions.Call(model, ModelActions.Remove, refresh), icon: "delete", style: "plain"),
            ],
        };
        return ViewBlocks.Section(
            EntriesSection,
            ViewBlocks.ListOf("sortableList", row),
            data: models.List(model, playlist.Entries, SourceLink.For("getPlaylist", $"playlists/{playlist.Id}")),
            staleOn: [ClientEventTypes.ItemState, ClientEventTypes.LibraryChanged],
            empty: ViewBlocks.EmptyState(Text(TextKeys.ViewItemsPlaylistEmpty)));
    }
}
