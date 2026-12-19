using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/account</c> (VIEWS.md 8.3): name and picture (remove through <c>deleteOwnAvatar</c>; a new picture is an
/// upload, so that button opens the WebUI account page), "change password" as a <c>handoff</c> to the WebUI account page
/// for every client (decision 2026-12-16: no <c>changeOwnPassword</c> form in a view, so no client handles a password
/// field) and sign out on all devices (<c>logoutAll</c>). Source: <c>getOwnUser</c>.
/// </summary>
public sealed class SettingsAccountViewRoute(UserAdminService users, WebUiPages pages, IServerTexts texts) : IViewRoute
{
    public const string Key = "account";
    public const string ProfileSection = "profile";
    public const string PasswordSection = "password";
    public const string SignOutSection = "sign-out";

    public string Pattern => "settings/account";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await users.GetOwnAsync(request.UserId, request.Viewer, cancellationToken).ConfigureAwait(false) is not { } user)
            return null;
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var profile = new List<Block>();
        if (user.AvatarUrl is { } avatar)
            profile.Add(new Block { Type = "image", V = 1, Props = ValueMap.Of(("url", avatar), ("aspect", "1:1")), A11y = new BlockA11y { Label = user.Name } });
        profile.Add(ViewBlocks.Text(user.Name, "headline"));
        var pictureButtons = new List<Block> { pages.Button(Text(TextKeys.OtherAccountPictureChange), WebUiPages.Account, "secondary") };
        if (user.AvatarUrl is not null)
        {
            pictureButtons.Add(ViewBlocks.Button(Text(TextKeys.OtherAccountPictureRemove),
                OtherBlocks.Call("deleteOwnAvatar", "DELETE", "users/me/avatar", then: OtherBlocks.Refresh(ProfileSection),
                    confirm: OtherBlocks.Destructive(Text(TextKeys.OtherAccountPictureRemove), Text(TextKeys.OtherAccountPictureRemove))),
                style: "destructive"));
        }
        profile.Add(OtherBlocks.Stack("horizontal", pictureButtons));

        var passwordLabel = Text(TextKeys.OtherAccountPasswordTitle);
        var password = OtherBlocks.Stack("vertical",
        [
            ViewBlocks.Text(Text(TextKeys.OtherAccountPasswordText), "secondary"),
            ViewBlocks.Button(passwordLabel, new HandoffAction { Url = WebUiPages.Account, Label = passwordLabel }, style: "secondary"),
        ]);

        var signOut = OtherBlocks.Stack("vertical",
        [
            ViewBlocks.Text(Text(TextKeys.OtherAccountSignOutText), "secondary"),
            ViewBlocks.Button(Text(TextKeys.OtherAccountSignOut),
                OtherBlocks.Call("logoutAll", "POST", "auth/logout-all",
                    confirm: OtherBlocks.Destructive(Text(TextKeys.OtherAccountSignOut), Text(TextKeys.OtherAccountSignOutConfirm), Text(TextKeys.OtherAccountSignOutText))),
                style: "destructive"),
        ]);

        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(ProfileSection, OtherBlocks.Stack("vertical", profile), Text(TextKeys.OtherAccountProfile)),
            ViewBlocks.Section(PasswordSection, password, Text(TextKeys.OtherAccountPasswordTitle)),
            ViewBlocks.Section(SignOutSection, signOut, Text(TextKeys.OtherAccountSignOut)),
        ]);
    }
}
