using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// The tabs of <c>settings</c> (VIEWS.md 8.3) in their order. Every <c>settings/*</c> view is of kind <c>tabs</c> and
/// starts with this switcher, the current tab selected.
/// </summary>
internal static class SettingsTabs
{
    public const string SectionId = "tabs";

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
        ("youtube", TextKeys.OtherSettingsTabYouTube),
        ("blocked", TextKeys.OtherSettingsTabBlocked),
        ("export", TextKeys.OtherSettingsTabExport),
    ];

    public static string Route(string key) => "settings/" + key;

    public static string Label(IServerTexts texts, string language, string key) =>
        texts.Format(language, All.Single(t => t.Key == key).TextKey);

    public static ViewSection Section(IServerTexts texts, string language, string? selected)
    {
        var tabs = new JsonArray([.. All.Select(t => (JsonNode)new JsonObject
        {
            ["key"] = t.Key,
            ["label"] = texts.Format(language, t.TextKey),
            ["route"] = Route(t.Key),
        })]);
        var props = selected is null ? ValueMap.Of(("tabs", tabs)) : ValueMap.Of(("selected", selected), ("tabs", tabs));
        return ViewBlocks.Section(SectionId, new Block { Type = "tabs", V = 1, Props = props });
    }

    /// <summary>A settings tab: kind <c>tabs</c>, titled with the tab label, the switcher first.</summary>
    public static ViewDocument Document(ViewRequest request, IServerTexts texts, string key, IEnumerable<ViewSection> sections) =>
        request.Document(Label(texts, request.Language, key), ViewKind.Tabs, [Section(texts, request.Language, key), .. sections]);
}
