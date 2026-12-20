using System.Globalization;
using System.Text.Json.Nodes;
using Humanizer;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Fixtures.Library;

/// <summary>Blocks and sections the fixture's contributions share; primitives only, so a primitive-only catalogue draws them as they are.</summary>
internal static class BookBlocks
{
    public static Block Text(PropValue text, string? style = null) =>
        new() { Type = "text", V = 1, Props = style is null ? ValueMap.Of(("text", text)) : ValueMap.Of(("text", text), ("style", style)) };

    public static ViewSection Section(string id, string title, Block block, SectionData? data = null, Block? empty = null) =>
        new() { Id = id, Title = title, Block = block, Data = data, Empty = empty };

    /// <summary>The empty state of a source-only section; without it the host drops the section (VIEWS.md 6.4).</summary>
    public static Block Empty(IAddonTexts texts, string language) => Text(texts.Format(language, "sections.empty"));

    /// <summary>A list over the host's <c>listItems</c> for one library.</summary>
    public static ViewSection Books(string id, string title, Guid libraryId, Block empty) =>
        Section(id, title, new Block { Type = "list", V = 1, Item = Text(PropValue.Bind(new BindingPath("title"))) }, new SectionData
        {
            Model = "ItemCard",
            Source = new DataSource
            {
                Operation = "listItems",
                Url = "/api/v1/items?libraryId=" + libraryId.ToString("D", CultureInfo.InvariantCulture),
            },
        }, empty);

    /// <summary>The details of a book from the addon's own named endpoint <c>details</c>.</summary>
    public static ViewSection Details(string id, string title, Guid itemId, Block empty) =>
        Section(id, title, Text(PropValue.Bind(new BindingPath("summary"))), new SectionData
        {
            Model = "BookDetails",
            Source = new DataSource
            {
                Operation = BooksAddon.Id + ":" + BooksEndpoints.Details,
                Url = $"/api/v1/addons/{BooksAddon.Id}/books/{itemId:D}/details",
            },
        }, empty);

    public static string? Title(JsonObject? node) => node?["title"]?.GetValue<string>() ?? node?["name"]?.GetValue<string>();
}

/// <summary><c>item/{id}</c> of books and booklets: the title and the details from the named endpoint.</summary>
public sealed class BookItemView(IAddonTexts texts) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id() is not { } id)
            return Task.FromResult<ViewDocument?>(null);
        var title = BookBlocks.Title(request.Item);
        return Task.FromResult<ViewDocument?>(request.Document(title, ViewKind.Page,
        [
            BookBlocks.Section("header", title ?? "", BookBlocks.Text(title ?? "", "title")),
            BookBlocks.Details("details", texts.Format(request.Language, "sections.details"), id, BookBlocks.Empty(texts, request.Language)),
        ]));
    }
}

/// <summary><c>library/{id}</c> of books libraries: the books of the library.</summary>
public sealed class BooksLibraryView(IAddonTexts texts) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id() is not { } id)
            return Task.FromResult<ViewDocument?>(null);
        return Task.FromResult<ViewDocument?>(request.Document(BookBlocks.Title(request.Library), ViewKind.Page,
            [BookBlocks.Books("books", texts.Format(request.Language, "sections.library"), id, BookBlocks.Empty(texts, request.Language))]));
    }
}

/// <summary>The library tab <c>authors</c>; its title is the tab label.</summary>
public sealed class AuthorsTab(IAddonTexts texts) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id() is not { } id)
            return Task.FromResult<ViewDocument?>(null);
        var label = texts.Format(request.Language, "libraryTabs.authors");
        return Task.FromResult<ViewDocument?>(request.Document(label, ViewKind.Page, [BookBlocks.Books("authors", label, id, BookBlocks.Empty(texts, request.Language))]));
    }
}

/// <summary>
/// The route <c>stats</c> (also the target of the navigation entry): a count text from the addon's translations, a line
/// written with the private Humanizer, a section on the addon's own <c>details</c> of <see cref="SampleBook"/>, and the
/// same section pointing at another addon's endpoint, which the host must remove.
/// </summary>
public sealed class StatsRoute(IAddonTexts texts) : IViewContributor
{
    public const string Route = "stats";

    public static readonly Guid SampleBook = new("6d1f0a52-3c47-4b8e-9a0e-2f5b7c9d1e30");

    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var title = texts.Format(request.Language, "routes.stats.title");
        var empty = BookBlocks.Empty(texts, request.Language);
        return Task.FromResult<ViewDocument?>(request.Document(title, ViewKind.Page,
        [
            BookBlocks.Section("count", title, BookBlocks.Text(texts.Format(request.Language, "stats.count",
                new Dictionary<string, object?> { ["count"] = 3 }))),
            BookBlocks.Section("probe", title, BookBlocks.Text(BooksEndpoints.ProbeText())),
            BookBlocks.Details("sample", texts.Format(request.Language, "sections.details"), SampleBook, empty),
            BookBlocks.Section("foreign", texts.Format(request.Language, "sections.foreign"), BookBlocks.Text(PropValue.Bind(new BindingPath("title"))),
                new SectionData
                {
                    Model = "ForeignList",
                    Source = new DataSource { Operation = "org.example.other:list", Url = "/api/v1/addons/org.example.other/list" },
                }, empty),
        ]));
    }

    public Task<AddonNavigationEntry?> BuildNavigationEntryAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<AddonNavigationEntry?>(new AddonNavigationEntry(texts.Format(request.Language, "navigation.stats"), Route, "book"));
    }
}

/// <summary>The route <c>fail</c>: always throws (the host answers 500 with the addon id).</summary>
public sealed class FailRoute : IViewContributor
{
    public const string Route = "fail";

    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("The fail route of the books fixture always fails.");
}

/// <summary>The settings tab <c>books</c>; its title is the tab label.</summary>
public sealed class BooksSettingsTab(IAddonTexts texts) : IViewContributor
{
    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult<ViewDocument?>(request.Document(texts.Format(request.Language, "settingsTabs.books"), ViewKind.Page,
            [BookBlocks.Section("hint", texts.Format(request.Language, "settingsTabs.books"), BookBlocks.Text(texts.Format(request.Language, "settings.books.hint")))]));
    }
}

/// <summary>
/// One section per slot (<see cref="ViewSlots"/>): by registered name. <c>admin</c> answers only for
/// <see cref="AddonViewRequest.AdminView"/>; <c>related</c> waits 6 seconds while the switch <c>slow</c> is on.
/// </summary>
public sealed class BooksSlotSections(IAddonTexts texts, IAddonStore store) : IViewContributor
{
    public const string About = "about";
    public const string Shelf = "shelf";
    public const string Related = "related";
    public const string Notes = "notes";
    public const string Admin = "admin";
    public const string Search = "books";

    public Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken) => Task.FromResult<ViewDocument?>(null);

    public async Task<ViewSection?> BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        switch (sectionId)
        {
            case About when request.Id() is { } id:
                return BookBlocks.Details(About, texts.Format(language, "sections.about"), id, BookBlocks.Empty(texts, language));
            case Shelf:
                return BookBlocks.Section(Shelf, texts.Format(language, "sections.shelf"), BookBlocks.Text(texts.Format(language, "sections.shelf")));
            case Related:
                if (await BooksEndpoints.IsOnAsync(store, BooksEndpoints.SlowSwitch, cancellationToken))
                    await Task.Delay(TimeSpan.FromSeconds(6), cancellationToken);
                return BookBlocks.Section(Related, texts.Format(language, "sections.related"), BookBlocks.Text(texts.Format(language, "sections.related")));
            case Notes:
                return BookBlocks.Section(Notes, texts.Format(language, "sections.notes"), BookBlocks.Text(texts.Format(language, "sections.notes")));
            case Admin when request.AdminView:
                return BookBlocks.Section(Admin, texts.Format(language, "sections.admin"), BookBlocks.Text(texts.Format(language, "sections.admin")));
            case Search:
                return BookBlocks.Section(Search, texts.Format(language, "sections.search"),
                    BookBlocks.Text(texts.Format(language, "sections.search")));
            default:
                return null;
        }
    }
}

/// <summary>A probe of the private library, so its version is really used.</summary>
internal static class HumanizerProbe
{
    public static string Text() => "books_fixture_stats".Humanize();
}
