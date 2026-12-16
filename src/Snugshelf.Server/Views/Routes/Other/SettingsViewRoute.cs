using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings</c> (VIEWS.md 8.3, 8.2 "User-generated content"): the tab switcher over every <c>settings/*</c> view,
/// entries to <c>keeps</c> and <c>history</c>, and the admin contact line when the server has one. Sources:
/// <c>getOwnUser</c> (the signed-in user), <c>getServerContact</c>.
/// </summary>
public sealed class SettingsViewRoute(ServerSettingsService settings, IServerTexts texts) : IViewRoute
{
    public const string MoreSection = "more";
    public const string ContactSection = "contact";

    public string Pattern => "settings";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var sections = new List<ViewSection>
        {
            SettingsTabs.Section(texts, language, null),
            ViewBlocks.Section(MoreSection, OtherBlocks.List("list",
            [
                ViewBlocks.Button(Text(TextKeys.OtherSettingsKeeps), new NavigateAction { Route = "keeps" }),
                ViewBlocks.Button(Text(TextKeys.OtherSettingsHistory), new NavigateAction { Route = "history" }),
            ])),
        };
        var contact = (await settings.ContactAsync(cancellationToken).ConfigureAwait(false)).Contact;
        if (!string.IsNullOrWhiteSpace(contact))
        {
            sections.Add(ViewBlocks.Section(ContactSection,
                ViewBlocks.Text(texts.Format(language, TextKeys.OtherSettingsContact, new Dictionary<string, object?> { ["contact"] = contact }), "secondary")));
        }

        return request.Document(Text(TextKeys.ViewRootSettings), ViewKind.Tabs, sections);
    }
}
