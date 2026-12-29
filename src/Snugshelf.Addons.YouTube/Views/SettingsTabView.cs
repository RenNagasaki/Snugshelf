using Snugshelf.Addons.Abstractions.Texts;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The settings tab <c>youtube</c> (VIEWS.md 8.3, D164): the caller's account link with the reason of <c>needs-relink</c>. Link
/// and relink need the Google consent in a browser, so they hand off to the WebUI; without an OAuth client the admin hint
/// replaces them. The host puts the settings switcher first and labels the tab with the title.
/// </summary>
internal sealed class SettingsTabView(YouTubeAccountService accounts, YouTubeSections sections, IAddonTexts texts) : IViewContributor
{
    public const string AccountSection = "account";
    public const string GooglePermissions = "https://myaccount.google.com/permissions";

    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        [YouTubeErrors.GrantRevoked] = YouTubeTexts.ReasonGrantRevoked,
        [YouTubeErrors.ClientInvalid] = YouTubeTexts.ReasonClientInvalid,
        [YouTubeErrors.ClientUnauthorized] = YouTubeTexts.ReasonClientUnauthorized,
        [YouTubeErrors.TokenUnreadable] = YouTubeTexts.ReasonTokenUnreadable,
        [YouTubeErrors.ClientChanged] = YouTubeTexts.ReasonClientChanged,
        [YouTubeErrors.OAuthNotConfigured] = YouTubeTexts.ReasonOAuthNotConfigured,
    };

    public async Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var account = await accounts.GetAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var title = texts.Format(request.Language, YouTubeTexts.SettingsTab);
        return request.Document(title, ViewKind.Page, [YouTubeBlocks.Section(AccountSection, YouTubeBlocks.Stack([.. Blocks(request.Language, account)]), title)]);
    }

    private IEnumerable<Block> Blocks(string language, YouTubeAccountView account)
    {
        yield return YouTubeBlocks.Text(State(language, account), "body");
        if (account is { State: YouTubeLink.NeedsRelink, Reason: { } reason } && Reasons.TryGetValue(reason, out var reasonKey))
            yield return YouTubeBlocks.Text(texts.Format(language, reasonKey), "secondary");
        if (!account.LinkAvailable)
        {
            yield return YouTubeBlocks.Text(texts.Format(language, YouTubeTexts.NotAvailableText), "secondary");
        }
        else if (account.State != YouTubeLink.Active)
        {
            var link = sections.LinkAccount(language, account.State == YouTubeLink.NeedsRelink);
            yield return YouTubeBlocks.Button(link.Label, link, "primary");
        }
        if (account.State == YouTubeAccountService.StateNone)
            yield break;
        var unlink = texts.Format(language, YouTubeTexts.AccountUnlink);
        yield return YouTubeBlocks.Button(unlink, new CallAction
        {
            Operation = YouTubeOperations.UnlinkYouTubeAccount,
            Method = "DELETE",
            Url = YouTubeBlocks.Url("account"),
            Then = new RefreshThen { Sections = [AccountSection] },
            Confirm = new ActionConfirm
            {
                Title = unlink,
                Message = texts.Format(language, YouTubeTexts.AccountUnlinkText),
                ConfirmLabel = unlink,
                Destructive = true,
            },
        }, "destructive");
        yield return YouTubeBlocks.Button(texts.Format(language, YouTubeTexts.AccountPermissions), new OpenUrlAction { Url = GooglePermissions }, "plain");
    }

    private string State(string language, YouTubeAccountView account) => account switch
    {
        { State: YouTubeLink.Active, ChannelTitle: { } channel } =>
            texts.Format(language, YouTubeTexts.AccountActive, new Dictionary<string, object?> { ["channel"] = channel }),
        { State: YouTubeLink.Active } => texts.Format(language, YouTubeTexts.AccountActiveNoChannel),
        { State: YouTubeLink.NeedsRelink } => texts.Format(language, YouTubeTexts.AccountNeedsRelink),
        _ => texts.Format(language, YouTubeTexts.AccountNone),
    };
}
