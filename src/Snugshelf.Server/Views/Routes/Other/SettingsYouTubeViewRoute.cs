using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/youtube</c> (VIEWS.md 8.3, 6.4 item 3, D164): the caller's YouTube account link from
/// <c>getYouTubeAccount</c>: the state with the reason of <c>needs-relink</c>; link and relink need the Google consent in
/// a browser, so they are a <c>handoff</c> to the WebUI page <c>/account/youtube</c>; unlink is a <c>call</c> of
/// <c>unlinkYouTubeAccount</c> with a confirm; the Google permissions page opens as an external link. Without an OAuth
/// client the admin hint replaces link and relink. A built-in settings tab (D168 (2)), served at <c>settings/youtube</c>.
/// </summary>
public sealed class SettingsYouTubeViewRoute(YouTubeAccountService accounts, WebUiPages pages, IServerTexts texts) : RouteViewContributor
{
    public const string Key = "youtube";
    public const string AccountSection = "account";
    public const string GooglePermissions = "https://myaccount.google.com/permissions";

    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        [YouTubeErrors.GrantRevoked] = TextKeys.OtherYouTubeReasonGrantRevoked,
        [YouTubeErrors.ClientInvalid] = TextKeys.OtherYouTubeReasonClientInvalid,
        [YouTubeErrors.ClientUnauthorized] = TextKeys.OtherYouTubeReasonClientUnauthorized,
        [YouTubeErrors.TokenUnreadable] = TextKeys.OtherYouTubeReasonTokenUnreadable,
        [YouTubeErrors.ClientChanged] = TextKeys.OtherYouTubeReasonClientChanged,
        [YouTubeErrors.OAuthNotConfigured] = TextKeys.OtherYouTubeReasonOAuthNotConfigured,
    };

    public override async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SettingsTabs.Document(request, texts, Key, [await SectionAsync(request, cancellationToken).ConfigureAwait(false)]);
    }

    public override async Task<ViewSection?> BuildSectionAsync(ViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return sectionId == AccountSection ? await SectionAsync(request, cancellationToken).ConfigureAwait(false) : null;
    }

    private async Task<ViewSection> SectionAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        var account = await accounts.GetAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var language = request.Language;
        string Text(string key, IReadOnlyDictionary<string, object?>? arguments = null) => texts.Format(language, key, arguments);
        var children = new List<Block>
        {
            ViewBlocks.Text(account.State switch
            {
                YouTubeAccountLink.Active when account.ChannelTitle is { } channel =>
                    Text(TextKeys.OtherYouTubeAccountActive, new Dictionary<string, object?> { ["channel"] = channel }),
                YouTubeAccountLink.Active => Text(TextKeys.OtherYouTubeAccountActiveNoChannel),
                YouTubeAccountLink.NeedsRelink => Text(TextKeys.OtherYouTubeAccountNeedsRelink),
                _ => Text(TextKeys.OtherYouTubeAccountNone),
            }, "body"),
        };
        if (account.State == YouTubeAccountLink.NeedsRelink && account.Reason is { } reason && Reasons.TryGetValue(reason, out var reasonKey))
            children.Add(ViewBlocks.Text(Text(reasonKey), "secondary"));
        if (!account.LinkAvailable)
        {
            children.Add(ViewBlocks.Text(Text(TextKeys.OtherYouTubeNotAvailableText), "secondary"));
        }
        else if (account.State != YouTubeAccountLink.Active)
        {
            var label = Text(account.State == YouTubeAccountLink.NeedsRelink ? TextKeys.OtherYouTubeAccountRelink : TextKeys.OtherYouTubeAccountLink);
            children.Add(ViewBlocks.Button(label, new HandoffAction { Url = pages.Url(WebUiPages.YouTubeAccount), Label = label }, style: "primary"));
        }
        if (account.State != YouTubeAccountService.StateNone)
        {
            var unlink = Text(TextKeys.OtherYouTubeAccountUnlink);
            children.Add(ViewBlocks.Button(unlink,
                OtherBlocks.Call("unlinkYouTubeAccount", "DELETE", "youtube/account", then: OtherBlocks.Refresh(AccountSection),
                    confirm: OtherBlocks.Destructive(unlink, unlink, Text(TextKeys.OtherYouTubeAccountUnlinkText))),
                style: "destructive"));
            children.Add(ViewBlocks.Button(Text(TextKeys.OtherYouTubeAccountPermissions), new OpenUrlAction { Url = GooglePermissions }, style: "plain"));
        }
        return ViewBlocks.Section(AccountSection, OtherBlocks.Stack("vertical", children), Text(TextKeys.OtherSettingsTabYouTube));
    }
}
