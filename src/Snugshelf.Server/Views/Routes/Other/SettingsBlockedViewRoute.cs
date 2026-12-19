using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Data.Social;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Other;

/// <summary>
/// <c>settings/blocked</c> (VIEWS.md 8.2, 8.3; App Store guideline 1.2): the users the signed-in user blocked over
/// <c>listOwnBlocks</c> (<c>BlockedUserView</c>), "Unblock" through <c>view.actions.unblock</c> (<c>unblockUser</c>), an
/// empty state; stale on <c>user-blocks</c>.
/// </summary>
public sealed class SettingsBlockedViewRoute(UserBlockService blocks, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Key = "blocked";
    public const string HintSection = "hint";
    public const string BlockedSection = "blocked";

    public string Pattern => "settings/blocked";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var blocked = await blocks.ListAsync(request.UserId, cancellationToken).ConfigureAwait(false);

        var model = EnrichedModels.BlockedUserView;
        var unblock = ViewBlocks.Button(Text(TextKeys.OtherBlockedUnblock),
            EntryActions.Call(model, ModelActions.Unblock, OtherBlocks.Refresh(BlockedSection)), style: "secondary");
        return SettingsTabs.Document(request, texts, Key,
        [
            ViewBlocks.Section(HintSection, ViewBlocks.Text(Text(TextKeys.OtherBlockedHint), "secondary"), Text(TextKeys.OtherSettingsTabBlocked)),
            ViewBlocks.Section(BlockedSection,
                ViewBlocks.ListOf("list", OtherBlocks.BoundRow("user.name", null, unblock)),
                data: models.List(model, blocked, SourceLink.For("listOwnBlocks", "users/me/blocks")),
                staleOn: [ClientEventTypes.UserBlocks],
                empty: ViewBlocks.EmptyState(Text(TextKeys.OtherBlockedEmpty))),
        ]);
    }
}
