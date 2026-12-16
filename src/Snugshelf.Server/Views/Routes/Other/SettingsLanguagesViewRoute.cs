using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/languages</c> (VIEWS.md 8.3 as amended by D163, D162): the language of the interface (German, English
/// or the server default) submitted to <c>setOwnLanguage</c>, and the theme music language submitted to
/// <c>setOwnThemeLanguage</c>. Source: <c>getOwnUser</c>; stale on <c>user-language</c> and <c>theme-language</c>.
/// </summary>
public sealed class SettingsLanguagesViewRoute(UserAdminService users, IServerTexts texts) : IViewRoute
{
    public const string Key = "languages";
    public const string LanguageSection = "language";
    public const string ThemeSection = "theme";

    public string Pattern => "settings/languages";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnAsync(request.UserId, request.Viewer, cancellationToken).ConfigureAwait(false) is not { } user)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var interfaceLanguage = OtherBlocks.Form(
            [
                OtherBlocks.Field("languagePicker", "language", Text(TextKeys.OtherLanguagesInterface), options:
                [
                    (null, Text(TextKeys.OtherLanguagesServerDefault)),
                    ("de", "Deutsch"),
                    ("en", "English"),
                ]),
            ],
            new JsonObject { ["language"] = user.Language },
            OtherBlocks.Submit("setOwnLanguage", "PUT", "users/me/language", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherLanguagesInterface));
        var theme = OtherBlocks.Form(
            [OtherBlocks.Field("toggle", "ownLanguage", Text(TextKeys.OtherLanguagesThemeOwn), help: Text(TextKeys.OtherLanguagesThemeOwnHelp))],
            new JsonObject { ["ownLanguage"] = user.ThemeOwnLanguage ?? false },
            OtherBlocks.Submit("setOwnThemeLanguage", "PUT", "users/me/theme-language", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherLanguagesThemeOwn));

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(LanguageSection, interfaceLanguage, Text(TextKeys.OtherLanguagesInterface), staleOn: [ClientEventTypes.UserLanguage]),
            ViewBlocks.Section(ThemeSection, theme, Text(TextKeys.OtherLanguagesTheme), staleOn: [ClientEventTypes.ThemeLanguage]),
        ]);
    }
}
