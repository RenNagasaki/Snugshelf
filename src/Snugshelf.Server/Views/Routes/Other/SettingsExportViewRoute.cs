using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/export</c> (VIEWS.md 8.3 as amended by D163): the data export is an authenticated file answer of
/// <c>exportMyData</c> and a view never puts a token into a URL, so the action is a <c>handoff</c> to the WebUI account
/// page, which runs the export, for every client.
/// </summary>
public sealed class SettingsExportViewRoute(IServerTexts texts) : IViewRoute
{
    public const string Key = "export";
    public const string ExportSection = "export";

    public string Pattern => "settings/export";

    public Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var label = Text(TextKeys.OtherExportAction);
        var export = OtherBlocks.Stack("vertical",
        [
            ViewBlocks.Text(Text(TextKeys.OtherExportText), "body"),
            ViewBlocks.Button(label, new HandoffAction { Url = WebUiPages.Account, Label = label }, style: "primary"),
        ]);
        return Task.FromResult<ViewDocument?>(SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(ExportSection, export, Text(TextKeys.OtherSettingsTabExport)),
        ]));
    }
}
