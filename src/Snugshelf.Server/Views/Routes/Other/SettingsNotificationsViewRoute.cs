using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/notifications</c> (VIEWS.md 8.3): one choice per notification kind registered now (core and available
/// addon kinds, <see cref="INotificationKinds"/>), labelled by <see cref="INotificationTexts"/>, as the list of
/// switched-off kinds the operation stores, submitted to <c>setOwnNotificationPrefs</c>. Source:
/// <c>getOwnNotificationPrefs</c>; stale on <c>notification-prefs</c>.
/// </summary>
public sealed class SettingsNotificationsViewRoute(NotificationService notifications, INotificationTexts kinds, IServerTexts texts) : IViewRoute
{
    public const string Key = "notifications";
    public const string PrefsSection = "prefs";

    public string Pattern => "settings/notifications";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await notifications.GetPrefsAsync(request.UserId, cancellationToken).ConfigureAwait(false) is not { } prefs)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var form = OtherBlocks.Form(
            [
                OtherBlocks.Field("multiSelect", "off", Text(TextKeys.OtherNotificationsOff), help: Text(TextKeys.OtherNotificationsHelp),
                    options: prefs.Kinds.Select(k => ((string?)k, kinds.Label(k, language)))),
            ],
            new JsonObject { ["off"] = OtherBlocks.Strings(prefs.Off) },
            OtherBlocks.Submit("setOwnNotificationPrefs", "PUT", "users/me/notification-prefs", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherSettingsTabNotifications));

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(PrefsSection, form, staleOn: [ClientEventTypes.NotificationPrefs]),
        ]);
    }
}
