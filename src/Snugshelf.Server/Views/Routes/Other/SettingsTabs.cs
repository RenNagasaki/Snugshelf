using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// The built-in tabs of <c>settings</c> (VIEWS.md 8.3) in their order. Every <c>settings/*</c> view is of kind
/// <c>tabs</c> and starts with this switcher, the current tab selected; <see cref="SettingsSwitcher"/> fits it to
/// the available addons. <see cref="All"/> also lists a hidden tab, so its key stays reserved.
/// </summary>
internal static class SettingsTabs
{
    public const string SectionId = "tabs";

    private static readonly ConditionalWeakTable<ViewSection, string> Switchers = new();

    public static readonly IReadOnlyList<(string Key, string TextKey)> All =
    [
        ("account", TextKeys.OtherSettingsTabAccount),
        ("sections", TextKeys.OtherSettingsTabSections),
        ("playback", TextKeys.OtherSettingsTabPlayback),
        ("languages", TextKeys.OtherSettingsTabLanguages),
        ("notifications", TextKeys.OtherSettingsTabNotifications),
        ("appearance", TextKeys.OtherSettingsTabAppearance),
        ("home", TextKeys.OtherSettingsTabHome),
        ("sidebar", TextKeys.OtherSettingsTabSidebar),
        ("devices", TextKeys.OtherSettingsTabDevices),
        ("api-keys", TextKeys.OtherSettingsTabApiKeys),
        ("self-import", TextKeys.OtherSettingsTabSelfImport),
        ("blocked", TextKeys.OtherSettingsTabBlocked),
        ("export", TextKeys.OtherSettingsTabExport),
    ];

    public static string Route(string key) => "settings/" + key;

    public static string Label(IServerTexts texts, string language, string key) =>
        texts.Format(language, All.Single(t => t.Key == key).TextKey);

    public static ViewSection Section(IServerTexts texts, string language, string? selected) =>
        Section(texts, language, selected, [], hidden: null);

    /// <summary>
    /// The switcher with <paramref name="extra"/> tabs after the built-in ones and without the built-in tab
    /// <paramref name="hidden"/>; the view of the hidden tab selects none.
    /// </summary>
    public static ViewSection Section(IServerTexts texts, string language, string? selected, IReadOnlyList<(string Key, string Label, string Route)> extra,
        string? hidden)
    {
        if (selected == hidden)
            selected = null;
        var entries = All.Where(t => t.Key != hidden).Select(t => (Key: t.Key, Label: texts.Format(language, t.TextKey), Route: Route(t.Key))).Concat(extra);
        var tabs = new JsonArray([.. entries.Select(t => (JsonNode)new JsonObject
        {
            ["key"] = t.Key,
            ["label"] = t.Label,
            ["route"] = t.Route,
        })]);
        var props = selected is null ? ValueMap.Of(("tabs", tabs)) : ValueMap.Of(("selected", selected), ("tabs", tabs));
        var section = ViewBlocks.Section(SectionId, new Block { Type = "tabs", V = 1, Props = props },
            staleOn: [ClientEventTypes.AddonsChanged]);
        Switchers.AddOrUpdate(section, selected ?? string.Empty);
        return section;
    }

    /// <summary>The tab a switcher of <see cref="Section(IServerTexts, string, string?)"/> selects (empty for none), <c>null</c> for any other section.</summary>
    public static string? SelectedOf(ViewSection section) => Switchers.TryGetValue(section, out var selected) ? selected : null;

    /// <summary>A settings tab: kind <c>tabs</c>, titled with the tab label, the switcher first.</summary>
    public static ViewDocument Document(ViewRequest request, IServerTexts texts, string key, IEnumerable<ViewSection> sections) =>
        request.Document(Label(texts, request.Language, key), ViewKind.Tabs, [Section(texts, request.Language, key), .. sections]);
}

/// <summary>
/// Fits the switcher of every built-in settings view to the available addons (it replaces each section
/// <see cref="SettingsTabs"/> built) and builds the switcher of the addon settings tabs: the built-in tabs, without the one
/// of <see cref="SettingsSelfImportViewRoute"/> while its import source is not available, then the addon tabs in load
/// order, each labelled with its document's title (a tab that fails or answers no document is left out).
/// </summary>
public sealed class SettingsSwitcher(ViewDispatch dispatch, IImportSourceRegistry importSources, IServerTexts texts) : ISettingsSwitcher, IViewDecorator
{
    public string SectionId => SettingsTabs.SectionId;

    public async Task<ViewSection> SectionAsync(ViewRequest request, string? selected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var addons = await request.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        var extra = new List<(string Key, string Label, string Route)>();
        foreach (var (key, route, contribution) in dispatch.Views.AddonSettingsTabs(addons))
        {
            var tabView = request with { Route = RouteString.Parse(route)!, Values = new Dictionary<string, string>(StringComparer.Ordinal) };
            var tabRequest = dispatch.Request(tabView, tabView);
            var built = await dispatch.Views.InvokeAsync(contribution, (c, token) => c.BuildAsync(tabRequest, token), cancellationToken).ConfigureAwait(false);
            if (built.Value?.Title is { Length: > 0 } label)
                extra.Add((key, label, route));
        }
        var selfImport = await SettingsSelfImportViewRoute.IsAvailableAsync(request, importSources, cancellationToken).ConfigureAwait(false);
        return SettingsTabs.Section(texts, request.Language, selected, extra, selfImport ? null : SettingsSelfImportViewRoute.Key);
    }

    public async Task<ViewDocument> DecorateAsync(ViewRequest request, ViewDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!document.Sections.Any(s => SettingsTabs.SelectedOf(s) is not null))
            return document;
        var sections = new List<ViewSection>(document.Sections.Count);
        foreach (var section in document.Sections)
            sections.Add(await DecorateAsync(request, section, cancellationToken).ConfigureAwait(false));
        return document with { Sections = sections };
    }

    public async Task<ViewSection> DecorateAsync(ViewRequest request, ViewSection section, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (SettingsTabs.SelectedOf(section) is not { } selected)
            return section;
        return await SectionAsync(request, selected.Length == 0 ? null : selected, cancellationToken).ConfigureAwait(false);
    }
}
