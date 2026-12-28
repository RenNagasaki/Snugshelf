using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Feeds;
using Snugshelf.Core.Libraries;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Kinds.Feeds;
using Snugshelf.Server.Views.Kinds.Library;
using Snugshelf.Server.Views.Routes.Browse;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// <c>item/{id}</c>: loads the item for the viewer (a hidden, unknown or merged-away id answers 404 before any
/// contribution runs) and dispatches by its kind (<see cref="ContractViews.ItemView"/>: the view of
/// the kind's addon while it is available, else the core default, decision 5), then places the item slot sections of
/// the available addons (<see cref="ViewDispatch.PlaceItemSlots"/>). A view whose kind is not a built-in one, or while a
/// loaded addon adds slot sections, is also stale on <c>addons-changed</c>.
/// </summary>
public sealed class ItemViewRoute(ItemService items, ILibraryTypeRegistry types, ViewDispatch dispatch) : IViewRoute
{
    private static readonly ViewContribution Default = new(null, typeof(DefaultItemViewBuilder), "core item view");

    public string Pattern => "item/{id:guid}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        if (await dispatch.DocumentAsync(call.Contribution, call.Request, request, cancellationToken).ConfigureAwait(false) is not { } document)
            return null;
        var slots = new Dictionary<string, IReadOnlyList<ViewSection>>(StringComparer.Ordinal);
        foreach (var slot in ViewDispatch.ItemSlots)
            slots[slot] = await dispatch.SlotAsync(request, slot, call.Host, call.Json, cancellationToken).ConfigureAwait(false);
        document = ViewDispatch.PlaceItemSlots(document, slots);
        return call.Stale ? ViewDispatch.StaleOnAddons(document) : document;
    }

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        ViewSection? section = null;
        foreach (var slot in ViewDispatch.ItemSlots)
            section ??= (await dispatch.SlotAsync(request, slot, call.Host, call.Json, cancellationToken, only: sectionId).ConfigureAwait(false)).FirstOrDefault();
        section ??= await dispatch.SectionAsync(call.Contribution, call.Request, sectionId, cancellationToken).ConfigureAwait(false);
        return section is not null && call.Stale ? ViewDispatch.StaleOnAddons(section) : section;
    }

    private sealed record Call(ViewContribution Contribution, AddonViewRequest Request, ItemViewRequest Host, JsonObject? Json, bool Stale);

    private async Task<Call?> PrepareAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await items.GetAsync(request.Viewer, request.Id(), cancellationToken).ConfigureAwait(false) is not { } item)
            return null;
        var addons = await request.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        var host = new ItemViewRequest(request, item);
        var contribution = dispatch.Views.ItemView(item.Kind.Value, addons) ?? Default;
        var slots = dispatch.Views.AnyAddon(AddonContributes.Slots);
        var json = contribution.AddonId is not null || slots ? dispatch.Json(item) : null;
        var builtInKind = types.All.FirstOrDefault(t => t.Kinds.Any(k => k.Kind == item.Kind)) is { AddonId: null };
        return new Call(contribution, dispatch.Request(request, host, item: json), host, json, slots || !builtInKind);
    }
}

/// <summary>
/// <c>library/{id}</c> and <c>library/{id}/{*sub}</c>: load the library for the user (a hidden or unknown library, or
/// one without views (<see cref="LibraryPages"/>), answers 404 before any contribution runs) and dispatch by its type
/// (<see cref="ContractViews.LibraryView"/>: the type's own view, else the shelf view for a registered type with a
/// listed top-level kind, also while its addon is not available; else the core feed view for a type a feed source
/// serves, <see cref="FeedLibraryViewBuilder.For"/>; every other type, also one not registered at this start or whose
/// own view's addon is not available, gets the core default). A built-in view answers its own sub-routes. The tabs an
/// addon adds to its type answer <c>library/{id}/addon/&lt;addonId&gt;/&lt;key&gt;</c>, labelled with their document's
/// title: they follow the shelf's own tabs in its switcher (<see cref="ShelfLibraryViewBuilder.WithTabs"/>); every
/// other view, which has none, gets a host <c>tabs</c> switcher (Start, then each tab). An addon type without the shelf
/// view gets the Stoebern tab under the rule of the built-in libraries (D169 (6)): <c>library/{id}/browse</c> lists the
/// <c>library</c> lists of the type's content kind (<see cref="ILibraryTypeRegistry.ContentKindOf"/>) and the switcher
/// names it after Start; without such a list the switcher leaves it out and the route redirects to <c>library/{id}</c>.
/// Views of a type that is not built in are also stale on <c>addons-changed</c>.
/// </summary>
public abstract class LibraryViewRouteBase(LibraryService libraries, ILibraryTypeRegistry types, ViewDispatch dispatch, IServerTexts texts, DiscoverRows discover,
    IFeedSourceRegistry feedSources, ShelfLibraryViewBuilder shelf)
    : IViewRoute
{
    public const string TabsSection = "tabs";
    public const string StartTabKey = "library";

    private static readonly ViewContribution Default = new(null, typeof(DefaultLibraryViewBuilder), "core library view");

    public abstract string Pattern { get; }

    /// <summary>The sub-route of an addon library tab.</summary>
    public static string TabRoute(string addonId, string key) => "addon/" + addonId + "/" + key;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        if (call.Browse)
            return call.BrowseLists.Count == 0 ? request.Redirect($"library/{call.Library.Id}") : ViewDispatch.StaleOnAddons(await BrowseAsync(request, call, cancellationToken).ConfigureAwait(false));
        if (await dispatch.DocumentAsync(call.Contribution, call.Request, request, cancellationToken).ConfigureAwait(false) is not { } document)
            return null;
        if (call.HasSwitcher && document.Redirect is null)
        {
            if (call.OnShelf)
            {
                var added = await AddonTabsAsync(request, call, null, cancellationToken).ConfigureAwait(false);
                document = document with { Sections = [.. document.Sections.Select(s => s.Id == TabsSection ? ShelfLibraryViewBuilder.WithTabs(s, added) : s)] };
            }
            else
            {
                var switcher = await SwitcherAsync(request, call, document.Title, cancellationToken).ConfigureAwait(false);
                document = document with { Kind = ViewKind.Tabs, Sections = [switcher, .. document.Sections] };
            }
        }
        return call.Stale ? ViewDispatch.StaleOnAddons(document) : document;
    }

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        ViewSection? section;
        if (call.Browse)
        {
            section = call.BrowseLists.Count == 0 ? null
                : (await BrowseAsync(request, call, cancellationToken).ConfigureAwait(false)).Sections.FirstOrDefault(s => s.Id == sectionId);
        }
        else if (call.HasSwitcher && !call.OnShelf && sectionId == TabsSection)
        {
            var title = (await dispatch.DocumentAsync(call.Contribution, call.Request, request, cancellationToken).ConfigureAwait(false))?.Title;
            section = await SwitcherAsync(request, call, title, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            section = await dispatch.SectionAsync(call.Contribution, call.Request, sectionId, cancellationToken).ConfigureAwait(false);
            if (section is not null && call.HasSwitcher && call.OnShelf && sectionId == TabsSection)
                section = ShelfLibraryViewBuilder.WithTabs(section, await AddonTabsAsync(request, call, null, cancellationToken).ConfigureAwait(false));
        }
        return section is not null && call.Stale ? ViewDispatch.StaleOnAddons(section) : section;
    }

    private sealed record Call(ViewContribution Contribution, AddonViewRequest Request, LibraryView Library, JsonObject? Json,
        IReadOnlyList<(string Key, ViewContribution Contribution)> Tabs, string? SelectedTab, bool Stale,
        IReadOnlyList<DiscoverProviderLists> BrowseLists, bool Browse, bool Shelf)
    {
        public bool HasSwitcher => Tabs.Count > 0 || BrowseLists.Count > 0;

        /// <summary>The shelf view answers this route itself and brings its switcher.</summary>
        public bool OnShelf => Shelf && SelectedTab is null;
    }

    /// <summary>The Stoebern tab of an addon type without the shelf view: the switcher with it selected, then the rows of its lists.</summary>
    private async Task<ViewDocument> BrowseAsync(ViewRequest request, Call call, CancellationToken cancellationToken)
    {
        var switcher = await SwitcherAsync(request, call, null, cancellationToken).ConfigureAwait(false);
        var rows = await discover.LibraryRowsAsync(request.Viewer, request.Language, call.BrowseLists, cancellationToken).ConfigureAwait(false);
        return request.Document(call.Library.Name, ViewKind.Tabs, [switcher, .. rows], [ViewBlocks.SearchButton(texts, request.Language)]);
    }

    private async Task<Call?> PrepareAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var library = await libraries.GetAsync(request.Id(), request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false);
        if (library is null || !LibraryPages.Has(library.Type, types.Kinds))
            return null;
        var sub = request.Values.GetValueOrDefault("sub");
        var addons = await request.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        var type = types.Find(library.Type);
        var tabs = type is null ? [] : dispatch.Views.LibraryTabs(type, addons);
        var contribution = (type is null ? null : dispatch.Views.LibraryView(type, addons)) ?? FeedLibraryViewBuilder.For(type, addons, feedSources) ?? Default;
        var onShelf = contribution.ContributorType == typeof(ShelfLibraryViewBuilder);
        var browseLists = onShelf || type?.AddonId is null
            ? []
            : await discover.ForLibraryAsync(library, types.ContentKindOf(library.Type), cancellationToken).ConfigureAwait(false);
        var browse = !onShelf && type?.AddonId is not null && sub == DiscoverRows.BrowseTab;
        string? selected = null;
        if (sub is not null && !browse)
        {
            if (TabOf(sub, tabs) is { } tab)
                (selected, contribution) = tab;
            else if (!onShelf && (contribution.AddonId is not null || tabs.Count > 0))
                return null;
        }
        var json = contribution.AddonId is not null || tabs.Count > 0 ? dispatch.Json(library) : null;
        var host = new LibraryViewRequest(request, library, sub);
        return new Call(contribution, dispatch.Request(request, host, library: json), library, json, tabs, selected, type?.AddonId is not null || type is null,
            browseLists, browse, onShelf);
    }

    private static (string Key, ViewContribution Contribution)? TabOf(string sub, IReadOnlyList<(string Key, ViewContribution Contribution)> tabs)
    {
        foreach (var tab in tabs)
        {
            if (sub == TabRoute(tab.Contribution.AddonId!, tab.Key))
                return tab;
        }
        return null;
    }

    /// <summary>
    /// The <c>tabs</c> section of a view without a switcher of its own: the shelf's tabs for an addon tab of a shelf
    /// library, else Start (the library view) and Stoebern when the library has catalogue lists; then the addon tabs.
    /// </summary>
    private async Task<ViewSection> SwitcherAsync(ViewRequest request, Call call, string? currentTitle, CancellationToken cancellationToken)
    {
        var library = call.Library;
        var selected = call.Browse ? DiscoverRows.BrowseTab
            : call.SelectedTab is { } tab ? AddonContributionValidator.ViewKey(call.Contribution.AddonId!, tab) : StartTabKey;
        var added = await AddonTabsAsync(request, call, currentTitle, cancellationToken).ConfigureAwait(false);
        if (call.Shelf)
            return ShelfLibraryViewBuilder.WithTabs(await shelf.SwitcherAsync(request, library, selected, cancellationToken).ConfigureAwait(false), added);
        var entries = new JsonArray
        {
            new JsonObject { ["key"] = StartTabKey, ["label"] = texts.Format(request.Language, TextKeys.BrowseTabStart), ["route"] = $"library/{library.Id}" },
        };
        if (call.BrowseLists.Count > 0)
        {
            entries.Add(new JsonObject
            {
                ["key"] = DiscoverRows.BrowseTab,
                ["label"] = texts.Format(request.Language, TextKeys.BrowseTabBrowse),
                ["route"] = $"library/{library.Id}/{DiscoverRows.BrowseTab}",
            });
        }
        foreach (var entry in added)
            entries.Add(entry);
        return ViewBlocks.Section(TabsSection, new Block { Type = "tabs", V = 1, Props = ValueMap.Of(("selected", selected), ("tabs", entries)) });
    }

    /// <summary>The switcher entry of every addon tab that answers a document, labelled with its title (<paramref name="currentTitle"/> for the selected one).</summary>
    private async Task<IReadOnlyList<JsonObject>> AddonTabsAsync(ViewRequest request, Call call, string? currentTitle, CancellationToken cancellationToken)
    {
        var library = call.Library;
        var entries = new List<JsonObject>();
        foreach (var (key, contribution) in call.Tabs)
        {
            var addonId = contribution.AddonId!;
            string? label;
            if (call.SelectedTab == key && call.Contribution.AddonId == addonId)
            {
                label = currentTitle;
            }
            else
            {
                var sub = TabRoute(addonId, key);
                var tabView = request with
                {
                    Route = RouteString.Parse($"library/{library.Id}/{sub}")!,
                    Values = new Dictionary<string, string>(StringComparer.Ordinal) { ["id"] = library.Id.ToString("D"), ["sub"] = sub },
                };
                var tabRequest = dispatch.Request(tabView, new LibraryViewRequest(tabView, library, sub), library: call.Json);
                var built = await dispatch.Views.InvokeAsync(contribution, (c, token) => c.BuildAsync(tabRequest, token), cancellationToken).ConfigureAwait(false);
                label = built.Value?.Title;
            }
            if (!string.IsNullOrWhiteSpace(label))
            {
                entries.Add(new JsonObject
                {
                    ["key"] = AddonContributionValidator.ViewKey(addonId, key),
                    ["label"] = label,
                    ["route"] = $"library/{library.Id}/{TabRoute(addonId, key)}",
                });
            }
        }
        return entries;
    }
}

public sealed class LibraryViewRoute(LibraryService libraries, ILibraryTypeRegistry types, ViewDispatch dispatch, IServerTexts texts, DiscoverRows discover,
    IFeedSourceRegistry feedSources, ShelfLibraryViewBuilder shelf)
    : LibraryViewRouteBase(libraries, types, dispatch, texts, discover, feedSources, shelf)
{
    public override string Pattern => "library/{id:guid}";
}

public sealed class LibrarySubViewRoute(LibraryService libraries, ILibraryTypeRegistry types, ViewDispatch dispatch, IServerTexts texts, DiscoverRows discover,
    IFeedSourceRegistry feedSources, ShelfLibraryViewBuilder shelf)
    : LibraryViewRouteBase(libraries, types, dispatch, texts, discover, feedSources, shelf)
{
    public override string Pattern => "library/{id:guid}/{*sub}";
}

/// <summary>
/// <c>addon/{addonId}/{*path}</c>: the routes and settings tabs of available addons (ADDONS.md 5.1, D168 (4)). An
/// unknown or unavailable addon, or a path none of its routes matches, is 404; a settings tab is a <c>tabs</c> document
/// with the settings switcher first (<see cref="ISettingsSwitcher"/>, the tab selected). Every section is also stale on
/// <c>addons-changed</c>.
/// </summary>
public sealed class AddonViewRoute(ViewDispatch dispatch, ISettingsSwitcher settings) : IViewRoute
{
    public string Pattern => "addon/{addonId}/{*path}";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        if (await dispatch.DocumentAsync(call.Contribution, call.Request, request, cancellationToken).ConfigureAwait(false) is not { } document)
            return null;
        if (call.SettingsTab is { } tab)
        {
            var switcher = await settings.SectionAsync(request, tab, cancellationToken).ConfigureAwait(false);
            document = document with { Kind = ViewKind.Tabs, Sections = [switcher, .. document.Sections] };
        }
        return ViewDispatch.StaleOnAddons(document);
    }

    public async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(request, cancellationToken).ConfigureAwait(false) is not { } call)
            return null;
        var section = call.SettingsTab is { } tab && sectionId == settings.SectionId
            ? await settings.SectionAsync(request, tab, cancellationToken).ConfigureAwait(false)
            : await dispatch.SectionAsync(call.Contribution, call.Request, sectionId, cancellationToken).ConfigureAwait(false);
        return section is null ? null : ViewDispatch.StaleOnAddons(section);
    }

    private sealed record Call(ViewContribution Contribution, AddonViewRequest Request, string? SettingsTab);

    private async Task<Call?> PrepareAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var addonId = request.Values["addonId"];
        var path = request.Values["path"].Split('/');
        var addons = await request.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        if (dispatch.Views.Route(addonId, path, addons) is not { } match)
            return null;
        var routed = request with { Values = match.Values };
        var tab = match.SettingsTab is { } key ? AddonContributionValidator.ViewKey(addonId, key) : null;
        return new Call(match.Contribution, dispatch.Request(routed, routed), tab);
    }
}

/// <summary>A built-in settings tab (<see cref="BuiltInSettingsTab"/>) as its route <c>settings/&lt;key&gt;</c> (decision 3: names stay).</summary>
public sealed class BuiltInSettingsTabRoute(BuiltInSettingsTab tab, ViewDispatch dispatch) : IViewRoute
{
    public string Pattern => "settings/" + tab.Key;

    private ViewContribution Contribution => new(null, tab.ContributorType, $"settings tab {tab.Key}");

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken) =>
        dispatch.DocumentAsync(Contribution, dispatch.Request(request, request), request, cancellationToken);

    public Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken) =>
        dispatch.SectionAsync(Contribution, dispatch.Request(request, request), sectionId, cancellationToken);
}

/// <summary>
/// The switcher every settings view starts with (VIEWS.md 8.3): the built-in tabs, then the settings tabs of the available
/// addons (in load order, key <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>, labelled with their
/// document's title), also stale on <c>addons-changed</c> while a loaded addon contributes settings tabs.
/// </summary>
public interface ISettingsSwitcher
{
    string SectionId { get; }

    Task<ViewSection> SectionAsync(ViewRequest request, string? selected, CancellationToken cancellationToken);
}
