using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Requests;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;

namespace Snugshelf.Server.Views.Routes.Browse;

/// <summary>
/// <c>requests</c> (VIEWS.md 8.2, 8.4): the user's own requests (never <c>scope=all</c>, also for admins) as a <c>list</c>
/// of <c>requestCard</c> bound to <c>labels.status</c> and <c>labels.quality</c> (store policy and the admin field rule
/// come from the enrichment); a card opens the title's Discover page. Under each card "Withdraw request" calls the
/// entry's <c>view.actions.cancel</c> (<c>cancelRequest</c>, own pending or failed requests), confirmed, then the list
/// refreshes.
/// </summary>
public sealed class RequestsViewRoute(IRequestService requests, ViewModels models, IServerTexts texts) : IViewRoute
{
    public const string Route = "requests";

    public const string MineSection = "mine";

    /// <summary>The page size of <c>listRequests</c>.</summary>
    public const int PageSize = 50;

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var page = await OwnRequests.PageAsync(requests, request.UserId, request.IsAdmin, 1, cancellationToken).ConfigureAwait(false);
        var next = page is { Total: > PageSize } ? "requests?page=2" : null;
        var card = new Block
        {
            Type = "requestCard",
            V = 1,
            Props = ValueMap.Of(
                ("title", PropValue.Bind("title")),
                ("status", PropValue.Bind("labels.status")),
                ("quality", PropValue.Bind("labels.quality")),
                ("poster", PropValue.Bind("view.poster"))),
            Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
        };
        var withdraw = ViewBlocks.Button(
            texts.Format(request.Language, TextKeys.BrowseTitleWithdraw),
            EntryActions.Call(EnrichedModels.RequestView, ModelActions.Cancel, new RefreshThen { Sections = [MineSection] }, new ActionConfirm
            {
                Title = texts.Format(request.Language, TextKeys.BrowseTitleWithdraw),
                Message = texts.Format(request.Language, TextKeys.BrowseRequestsWithdrawQuestion),
                ConfirmLabel = texts.Format(request.Language, TextKeys.BrowseTitleWithdrawConfirm),
                Destructive = true,
            }),
            style: "destructive");
        var entry = new Block { Type = "stack", V = 1, Props = ValueMap.Of(("axis", "vertical")), Children = [card, withdraw] };
        var mine = ViewBlocks.Section(
            MineSection,
            ViewBlocks.ListOf("list", entry),
            data: models.List(EnrichedModels.RequestView, page?.Items ?? [], SourceLink.For("listRequests", "requests?page=1", next)),
            staleOn: [ClientEventTypes.RequestChanged],
            empty: ViewBlocks.EmptyState(texts.Format(request.Language, TextKeys.BrowseRequestsEmpty)));
        return request.Document(texts.Format(request.Language, TextKeys.BrowseRequestsTitle), ViewKind.Page, [mine]);
    }
}
