using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Root;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/sidebar</c> (VIEWS.md 8.3, D150): the entries of the <c>root</c> navigation in their current order as a
/// <c>sortableList</c>; every move button calls <c>setOwnSidebarOrder</c> with the whole new order. The entries come
/// from the <c>root</c> route itself, so both always show the same set. Sources: <c>getOwnUser</c> (<c>sidebarOrder</c>),
/// <c>listLibraries</c>; stale on <c>sidebar-order</c> and <c>library-changed</c>.
/// </summary>
public sealed class SettingsSidebarViewRoute(IServiceProvider services, IServerTexts texts) : IViewRoute
{
    public const string Key = "sidebar";
    public const string EntriesSection = "entries";

    private readonly Lazy<RootViewRoute> _root = new(() => ActivatorUtilities.CreateInstance<RootViewRoute>(services));

    public string Pattern => "settings/sidebar";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await _root.Value.BuildAsync(request, cancellationToken).ConfigureAwait(false) is not { } root)
            return null;
        var entries = root.Sections.Single(s => s.Id == RootViewRoute.NavigationSection).Block.Children!
            .Select(b => (Key: b.Props!["key"].AsString()!, Label: b.Props!["label"].AsString()!))
            .ToList();
        var order = entries.Select(e => e.Key).ToList();
        var language = request.Language;

        var rows = entries.Select((entry, index) => OtherBlocks.Row(entry.Label, null,
            SortableRows.MoveButtons(texts, language, entry.Label, order, index, keys =>
                OtherBlocks.Call("setOwnSidebarOrder", "PUT", "users/me/sidebar-order",
                    ValueMap.Of(("order", OtherBlocks.Strings(keys))), OtherBlocks.Refresh(EntriesSection)))));
        var list = OtherBlocks.List("sortableList", rows) with { Props = ValueMap.Of(("label", texts.Format(language, TextKeys.OtherSettingsTabSidebar))) };
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(EntriesSection, list, staleOn: [ClientEventTypes.SidebarOrder, ClientEventTypes.LibraryChanged]),
        ]);
    }
}
