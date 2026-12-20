using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Metadata.Anime;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;
using Snugshelf.Server.Views.Routes.Browse;

namespace Snugshelf.Server.Views.Kinds.Library;

/// <summary>
/// The library views of types with a listed top-level kind, today movie and show libraries (VIEWS.md 8.2, D155, D165): a
/// <c>tabs</c> document whose first section
/// switches Start, Stoebern (with a catalogue provider only), Regal, Kollektionen and Genres. <c>library/{id}</c> is the
/// Start tab; <c>library/{id}/browse</c> without the Stoebern tab redirects to Start; an unknown sub-route is 404. Clip
/// libraries have no views (decision 2026-12-16, <see cref="LibraryPages"/>).
/// </summary>
public sealed class ShelfLibraryViewBuilder(
    HomeSections home,
    DiscoverRows discover,
    ItemService items,
    CollectionService collections,
    ViewFeatures features,
    ViewModels models,
    IServerTexts texts,
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemKinds kinds) : LibraryViewContributor
{
    public const string Start = "start";
    public const string Browse = "browse";
    public const string Shelf = "shelf";
    public const string Collections = "collections";
    public const string Genres = "genres";

    public const string TabsSection = "tabs";
    public const string FiltersSection = "filters";
    public const string GridSection = "grid";
    public const string CreateSection = "create";

    /// <summary>At most this many genre rows (each a query); the rest stays in the Regal filter.</summary>
    public const int MaxGenreRows = 30;

    public const int GenreRowLimit = 20;

    private static readonly string[] Sorts = ["title", "addedAt", "year", "rating", "releaseDate"];

    /// <summary>The built-in types this view answers: those with a listed top-level kind (a capability check, D165).</summary>
    public static bool Covers(ILibraryTypeHandler type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kinds.Any(d => d.Role.IsTopLevel() && d.Flags.HasFlag(ItemKindFlags.Listed));
    }

    public override async Task<ViewDocument?> BuildAsync(LibraryViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (view, library) = (request.View, request.Library);
        var hasBrowse = features.CatalogueProvider;
        var tab = request.SubRoute ?? Start;
        if (tab == Browse && !hasBrowse)
            return view.Redirect($"library/{library.Id}/{Start}");
        var content = tab switch
        {
            Start => await StartAsync(view, library, cancellationToken).ConfigureAwait(false),
            Browse => await BrowseAsync(view, library, cancellationToken).ConfigureAwait(false),
            Shelf => await ShelfAsync(view, library, cancellationToken).ConfigureAwait(false),
            Collections => await CollectionsAsync(view, library, cancellationToken).ConfigureAwait(false),
            Genres => await GenresAsync(view, library, cancellationToken).ConfigureAwait(false),
            _ => null,
        };
        if (content is null)
            return null;
        return view.Document(library.Name, ViewKind.Tabs, [Tabs(view.Language, library, tab, hasBrowse), .. content], [ViewBlocks.SearchButton(texts, view.Language)]);
    }

    private static bool Anime(LibraryView library) =>
        library.Settings[AnimeLibrarySetting.Key] is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    /// <summary>The type's first top-level kind with <see cref="ItemKindFlags.Listed"/>: the kind of the Regal grid and the Genres rows.</summary>
    private ItemKindDescriptor? TopKind(string libraryType) =>
        kinds.ForLibraryType(libraryType).FirstOrDefault(d => d.Role.IsTopLevel() && d.Flags.HasFlag(ItemKindFlags.Listed));

    private ItemKind TopKind(LibraryView library) => TopKind(library.Type)!.Kind;

    private ViewSection Tabs(string language, LibraryView library, string selected, bool hasBrowse)
    {
        var tabs = new List<(string Key, string Text)> { (Start, TextKeys.BrowseTabStart) };
        if (hasBrowse)
            tabs.Add((Browse, TextKeys.BrowseTabBrowse));
        tabs.AddRange([(Shelf, TextKeys.BrowseTabShelf), (Collections, TextKeys.BrowseTabCollections), (Genres, TextKeys.BrowseTabGenres)]);
        var list = new JsonArray([.. tabs.Select(t => (JsonNode)new JsonObject
        {
            ["key"] = t.Key,
            ["label"] = texts.Format(language, t.Text),
            ["route"] = $"library/{library.Id}/{t.Key}",
        })]);
        return ViewBlocks.Section(TabsSection, new Block { Type = "tabs", V = 1, Props = ValueMap.Of(("selected", selected), ("tabs", list)) });
    }

    private async Task<IReadOnlyList<ViewSection>> StartAsync(ViewRequest view, LibraryView library, CancellationToken cancellationToken)
    {
        var sections = await home.BuildAsync(view, library.Id, cancellationToken).ConfigureAwait(false);
        return sections.Count > 0 ? sections : [BrowseBlocks.EmptySection("empty", ViewBlocks.EmptyState(texts.Format(view.Language, TextKeys.CommonEmptyShelf)))];
    }

    private async Task<IReadOnlyList<ViewSection>> BrowseAsync(ViewRequest view, LibraryView library, CancellationToken cancellationToken)
    {
        var rows = await discover.BuildAsync(view.Viewer, view.Language, DiscoverRows.ForLibrary(TopKind(library.Type)?.ContentKind, Anime(library)), withCategory: false, cancellationToken)
            .ConfigureAwait(false);
        return rows.Count > 0 ? rows : [BrowseBlocks.EmptySection("unavailable", ViewBlocks.EmptyState(texts.Format(view.Language, TextKeys.BrowseDiscoverUnavailable)))];
    }

    private async Task<IReadOnlyList<ViewSection>> ShelfAsync(ViewRequest view, LibraryView library, CancellationToken cancellationToken)
    {
        var language = view.Language;
        string Text(string key) => texts.Format(language, key);
        var topKind = TopKind(library);
        var kind = AddonItemQuery.KindName(topKind);
        var sort = view.QueryValue("sort") is { } s && Sorts.Contains(s) ? s : "title";
        var desc = view.QueryValue("desc") == "true";
        var watched = view.QueryValue("watched") switch { "true" => true, "false" => (bool?)false, _ => null };
        var resolution = view.QueryValue("resolution") is "sd" or "hd" or "uhd" ? view.QueryValue("resolution") : null;
        var facets = (await items.FacetsAsync(view.Viewer, new ItemQuery(library.Id, topKind, null, null, null, false, null, null), cancellationToken)
            .ConfigureAwait(false)).Value;
        var genre = view.QueryValue("genre") is { Length: > 0 } g && facets?.Genres.Any(f => f.Value == g) == true ? g : null;
        var startAt = sort == "title" && view.QueryValue("startAt") is { Length: 1 } letter && (letter == "#" || char.IsAsciiLetterUpper(letter[0])) ? letter : null;

        var limit = ViewResolver.MaxInlineEntries;
        var parsedSort = Enum.Parse<ItemSort>(sort, ignoreCase: true);
        var query = new ItemQuery(library.Id, topKind, null, genre, null, false, null, limit, Watched: watched, Resolution: resolution, Sort: parsedSort,
            Desc: desc, StartAt: startAt);
        var page = (await items.ListAsync(view.Viewer, query, cancellationToken).ConfigureAwait(false)).Value;
        var path = SourceLink.WithQuery("items", SourceLink.Query(("libraryId", library.Id), ("kind", kind), ("sort", sort), ("desc", desc ? true : null),
            ("genre", genre), ("watched", watched), ("resolution", resolution), ("startAt", startAt), ("limit", limit)));
        var next = page?.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;

        var filters = new JsonArray(
            Filter("genre", Text(TextKeys.BrowseShelfGenre), genre,
                [(string.Empty, Text(TextKeys.BrowseShelfAllGenres)), .. (facets?.Genres ?? []).Select(f => (f.Value, f.Value))]),
            Filter("watched", Text(TextKeys.BrowseShelfWatched), watched is { } w ? (w ? "true" : "false") : null,
                [(string.Empty, Text(TextKeys.BrowseShelfAny)), ("false", Text(TextKeys.BrowseShelfUnwatched)), ("true", Text(TextKeys.BrowseShelfWatchedOnly))]),
            Filter("resolution", Text(TextKeys.BrowseShelfResolution), resolution,
                [(string.Empty, Text(TextKeys.BrowseShelfAllResolutions)), ("sd", "SD"), ("hd", "HD"), ("uhd", "4K")]));
        var filterBar = new Block
        {
            Type = "filterBar",
            V = 1,
            Props = ValueMap.Of(
                ("sort", sort),
                ("sortLabel", Text(TextKeys.BrowseShelfSort)),
                ("sortOptions", ViewBlocks.Options([
                    ("title", Text(TextKeys.BrowseSortTitle)), ("addedAt", Text(TextKeys.BrowseSortAddedAt)), ("year", Text(TextKeys.BrowseSortYear)),
                    ("rating", Text(TextKeys.BrowseSortRating)), ("releaseDate", Text(TextKeys.BrowseSortReleaseDate))])),
                ("desc", desc),
                ("filters", filters),
                ("facetsUrl", SourceLink.Api(SourceLink.WithQuery("items/facets", SourceLink.Query(("libraryId", library.Id), ("kind", kind)))))),
            Action = new NavigateAction { Route = $"library/{library.Id}/{Shelf}", Replace = true },
            A11y = new BlockA11y { Label = Text(TextKeys.BrowseShelfFilters) },
        };
        var grid = ViewBlocks.Section(
            GridSection,
            ViewBlocks.ListOf("posterGrid", ViewBlocks.ItemCard(extra: ValueMap.Of(("watched", PropValue.Bind("userState.watched")))), ValueMap.Of(("letterIndex", sort == "title"))),
            data: models.List("ItemCard", page?.Items ?? [], SourceLink.For("listItems", path, next)),
            staleOn: [$"{ClientEventTypes.LibraryChanged}:{library.Id}", ClientEventTypes.ItemState],
            empty: ViewBlocks.EmptyState(Text(TextKeys.CommonEmptyShelf)));
        return [ViewBlocks.Section(FiltersSection, filterBar, staleOn: [$"{ClientEventTypes.LibraryChanged}:{library.Id}"]), grid];
    }

    private static JsonObject Filter(string name, string label, string? value, IEnumerable<(string? Value, string Label)> options) =>
        new() { ["name"] = name, ["label"] = label, ["options"] = ViewBlocks.Options(options), ["value"] = value ?? string.Empty };

    private async Task<IReadOnlyList<ViewSection>> CollectionsAsync(ViewRequest view, LibraryView library, CancellationToken cancellationToken)
    {
        string Text(string key) => texts.Format(view.Language, key);
        var list = (await collections.ListAsync(view.Viewer, library.Id, null, cancellationToken).ConfigureAwait(false)).Value ?? [];
        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(
                Collections,
                ViewBlocks.ListOf("posterGrid", BrowseBlocks.Card("name")),
                data: models.List("CollectionView", list, SourceLink.For("listLibraryCollections", $"libraries/{library.Id}/collections")),
                staleOn: [$"{ClientEventTypes.LibraryChanged}:{library.Id}"],
                empty: ViewBlocks.EmptyState(Text(TextKeys.BrowseCollectionsEmpty))),
        };
        if (!await GuestAsync(view.UserId, cancellationToken).ConfigureAwait(false))
        {
            var form = FormBlocks.Form(
                [FormBlocks.Field("textField", new FieldProps { Name = "name", Label = Text(TextKeys.BrowseCollectionsName), Required = true, MaxLength = 300 })],
                new JsonObject { ["libraryId"] = library.Id.ToString(), ["kind"] = "manual", ["name"] = string.Empty },
                new SubmitAction { Operation = "createCollection", Method = "POST", Url = SourceLink.Api("collections"), Then = new RefreshThen { Sections = [Collections] } })
                with { A11y = new BlockA11y { Label = Text(TextKeys.BrowseCollectionsCreateSubmit) } };
            sections.Add(ViewBlocks.Section(CreateSection, form, title: Text(TextKeys.BrowseCollectionsCreate)));
        }
        return sections;
    }

    private async Task<bool> GuestAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.IsGuest).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ViewSection>> GenresAsync(ViewRequest view, LibraryView library, CancellationToken cancellationToken)
    {
        var topKind = TopKind(library);
        var kind = AddonItemQuery.KindName(topKind);
        var facets = (await items.FacetsAsync(view.Viewer, new ItemQuery(library.Id, topKind, null, null, null, false, null, null), cancellationToken)
            .ConfigureAwait(false)).Value;
        var sections = new List<ViewSection>();
        foreach (var (genre, index) in (facets?.Genres ?? []).Where(f => f.Count > 0).Take(MaxGenreRows).Select((g, i) => (g, i)))
        {
            var query = new ItemQuery(library.Id, topKind, null, genre.Value, null, false, null, GenreRowLimit);
            var page = (await items.ListAsync(view.Viewer, query, cancellationToken).ConfigureAwait(false)).Value;
            if (page is not { Items.Count: > 0 })
                continue;
            var path = SourceLink.WithQuery("items", SourceLink.Query(("libraryId", library.Id), ("kind", kind), ("genre", genre.Value), ("limit", GenreRowLimit)));
            var next = page.NextCursor is { } cursor ? path + "&" + SourceLink.Query(("cursor", cursor)) : null;
            var title = texts.Format(view.Language, TextKeys.BrowseGenresRow,
                new Dictionary<string, object?> { ["genre"] = genre.Value, ["count"] = genre.Count, ["n"] = genre.Count });
            sections.Add(ViewBlocks.Section(
                $"genre-{index}",
                ViewBlocks.ListOf("hubRow", ViewBlocks.ItemCard()),
                title: title,
                data: models.List("ItemCard", page.Items, SourceLink.For("listItems", path, next)),
                staleOn: [$"{ClientEventTypes.LibraryChanged}:{library.Id}", ClientEventTypes.ItemState]));
        }
        return sections.Count > 0 ? sections : [BrowseBlocks.EmptySection("empty", ViewBlocks.EmptyState(texts.Format(view.Language, TextKeys.BrowseGenresEmpty)))];
    }
}
