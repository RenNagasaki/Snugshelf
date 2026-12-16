using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/appearance</c> (VIEWS.md 8.3, D151): the own ambient backdrop switch, submitted to <c>updateOwnUser</c>
/// with the stored playback preferences in the values (that operation replaces them), and a note when the server has
/// switched the backdrop off for everyone. Sources: <c>getOwnUser</c>, <c>getPresentationSettings</c>.
/// </summary>
public sealed class SettingsAppearanceViewRoute(
    UserAdminService users,
    ServerSettingsService settings,
    IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
    IServerTexts texts) : IViewRoute
{
    public const string Key = "appearance";
    public const string BackdropSection = "backdrop";

    public string Pattern => "settings/appearance";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnAsync(request.UserId, request.Viewer, cancellationToken).ConfigureAwait(false) is not { } user)
            return null;
        var presentation = await settings.PresentationAsync(cancellationToken).ConfigureAwait(false);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var children = new List<Block> { ViewBlocks.Text(Text(TextKeys.OtherAppearanceBackdropHelp), "secondary") };
        if (!presentation.AmbientBackdropEnabled)
            children.Add(ViewBlocks.Text(Text(TextKeys.OtherAppearanceServerOff), "secondary"));
        children.Add(OtherBlocks.Form(
            [OtherBlocks.Field("toggle", "ambientBackdrop", Text(TextKeys.OtherAppearanceBackdrop))],
            new JsonObject
            {
                ["playbackPrefs"] = JsonSerializer.SerializeToNode(user.PlaybackPrefs, json.Value.SerializerOptions),
                ["ambientBackdrop"] = user.AmbientBackdrop ?? true,
            },
            OtherBlocks.Submit("updateOwnUser", "PUT", "users/me", new ToastThen { Text = Text(TextKeys.OtherSaved) }),
            Text(TextKeys.OtherAppearanceBackdrop)));

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(BackdropSection, OtherBlocks.Stack("vertical", children), Text(TextKeys.OtherAppearanceBackdropTitle)),
        ]);
    }
}
