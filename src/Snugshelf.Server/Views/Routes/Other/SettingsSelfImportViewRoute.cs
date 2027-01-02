using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/self-import</c> (VIEWS.md 8.3, 6.4 item 3, D155 (h)): the Plex self-import needs the Plex sign-in page
/// in a browser, so the view explains it and opens the WebUI page that runs the PIN flow (<c>createSelfImportPin</c>,
/// <c>checkSelfImportPin</c>, <c>listSelfImportServers</c>, <c>startSelfImport</c>); a client without a web engine gets
/// a hand-off to that page. While the type <c>plex</c> is not available (its addon is off) the view only says so, and
/// <see cref="SettingsSwitcher"/> leaves the tab out.
/// </summary>
public sealed class SettingsSelfImportViewRoute(WebUiPages pages, IImportSourceRegistry importSources, IServerTexts texts) : IViewRoute
{
    public const string Key = "self-import";
    public const string PlexSection = "plex";

    private const string PlexType = "plex";

    public string Pattern => "settings/self-import";

    /// <summary>Whether the type behind the WebUI page of this view offers a self-import now (one snapshot per request).</summary>
    public static async Task<bool> IsAvailableAsync(ViewRequest request, IImportSourceRegistry importSources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(importSources);
        var snapshot = await request.Addons.ImportSourcesAsync(cancellationToken).ConfigureAwait(false);
        return importSources.AvailableFor(snapshot, PlexType)?.Has(ImportSourceCapabilities.SelfImport) == true;
    }

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var plex = await IsAvailableAsync(request, importSources, cancellationToken).ConfigureAwait(false)
            ? OtherBlocks.Stack("vertical",
            [
                ViewBlocks.Text(Text(TextKeys.OtherSelfImportIntro), "body"),
                ViewBlocks.Text(Text(TextKeys.OtherSelfImportHint), "secondary"),
                pages.Button(Text(TextKeys.OtherSelfImportSignIn), WebUiPages.PlexSelfImport, "primary"),
            ])
            : ViewBlocks.Text(Text(TextKeys.OtherSelfImportUnavailable), "body");
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(PlexSection, plex, Text(TextKeys.OtherSettingsTabSelfImport), staleOn: [ClientEventTypes.AddonsChanged]),
        ]);
    }
}
