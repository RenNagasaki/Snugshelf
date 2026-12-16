using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/self-import</c> (VIEWS.md 8.3, 6.4 item 3, D155 (h)): the Plex self-import needs the Plex sign-in page
/// in a browser, so the view explains it and opens the WebUI page that runs the PIN flow (<c>createSelfImportPin</c>,
/// <c>checkSelfImportPin</c>, <c>listSelfImportServers</c>, <c>startSelfImport</c>); a client without a web engine gets
/// a hand-off to that page.
/// </summary>
public sealed class SettingsSelfImportViewRoute(WebUiPages pages, IServerTexts texts) : IViewRoute
{
    public const string Key = "self-import";
    public const string PlexSection = "plex";

    public string Pattern => "settings/self-import";

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var plex = OtherBlocks.Stack("vertical",
        [
            ViewBlocks.Text(Text(TextKeys.OtherSelfImportIntro), "body"),
            ViewBlocks.Text(Text(TextKeys.OtherSelfImportHint), "secondary"),
            pages.Button(Text(TextKeys.OtherSelfImportSignIn), WebUiPages.PlexSelfImport, "primary"),
        ]);
        return Task.FromResult<ViewDocument?>(SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(PlexSection, plex, Text(TextKeys.OtherSettingsTabSelfImport)),
        ]));
    }
}
