using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.Server.Api;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Enrichment;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>
/// <c>notifications</c> (VIEWS.md 8.2): the own notifications (<c>listNotifications</c>, newest first, query
/// <c>before</c> for the next page) as a list of <c>notificationItem</c>s showing <c>labels.text</c> with "mark as read"
/// and delete (<c>view.actions.markRead</c>, <c>delete</c>), "mark all read" (<c>markAllNotificationsRead</c>) in the
/// toolbar, and the open recommendations (<c>listRecommendations</c>) with their note, hide, report and block
/// (<c>view.actions.dismiss</c>, <c>report</c>, <c>blockSender</c>). Every entry opens its title.
/// </summary>
public sealed class NotificationsViewRoute(
    NotificationService notifications,
    RecommendationReader recommendations,
    SocialSections social,
    ViewModels models,
    IServerTexts texts) : IViewRoute
{
    public const string NotificationsSection = "notifications";
    public const string RecommendationsSection = "recommendations";

    public string Pattern => "notifications";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        var before = request.QueryValue("before");
        var page = await notifications.ListAsync(request.Viewer, language, before, NotificationService.DefaultLimit, cancellationToken).ConfigureAwait(false);
        if (page is null)
            return null;
        var sections = new List<ViewSection> { Notifications(request, before, page) };
        if (before is null)
        {
            var open = await recommendations.ReadAsync(request.Viewer, null, cancellationToken).ConfigureAwait(false);
            sections.Add(Recommendations(request, open));
        }

        var markAll = ViewBlocks.Button(
            texts.Format(language, TextKeys.ViewItemsMarkAllRead),
            new CallAction
            {
                Operation = "markAllNotificationsRead",
                Method = "POST",
                Url = SourceLink.Api("notifications/read-all"),
                Then = new RefreshThen { Sections = [NotificationsSection] },
            },
            icon: "check");
        return request.Document(texts.Format(language, TextKeys.ViewItemsNotificationsTitle), ViewKind.Page, sections, [markAll]);
    }

    private ViewSection Notifications(ViewRequest request, string? before, NotificationPage page)
    {
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        var refresh = new RefreshThen { Sections = [NotificationsSection] };
        var model = EnrichedModels.NotificationView;
        var row = new Block
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", "horizontal")),
            Children =
            [
                new Block
                {
                    Type = "notificationItem",
                    V = 1,
                    Props = ValueMap.Of(("text", PropValue.Bind("labels.text")), ("time", PropValue.Bind("labels.relative"))),
                    Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) },
                },
                ViewBlocks.Button(Text(TextKeys.ViewItemsMarkRead), EntryActions.Call(model, ModelActions.MarkRead, refresh), icon: "check", style: "plain"),
                ViewBlocks.Button(Text(TextKeys.ViewItemsNotificationDelete),
                    EntryActions.Call(model, ModelActions.Delete, refresh, new ActionConfirm
                    {
                        Message = Text(TextKeys.ViewItemsNotificationDeleteQuestion),
                        ConfirmLabel = Text(TextKeys.ViewItemsConfirmDelete),
                        Destructive = true,
                    }),
                    icon: "delete", style: "plain"),
            ],
        };
        var next = page.NextBefore is { } cursor ? SourceLink.WithQuery("notifications", SourceLink.Query(("before", cursor))) : null;
        var source = SourceLink.For("listNotifications", SourceLink.WithQuery("notifications", SourceLink.Query(("before", before))), next);
        return ViewBlocks.Section(
            NotificationsSection,
            ViewBlocks.ListOf("list", row),
            data: models.List(model, page.Items, source),
            staleOn: [ClientEventTypes.Notification],
            empty: ViewBlocks.EmptyState(Text(TextKeys.ViewItemsNotificationsEmpty)));
    }

    private ViewSection Recommendations(ViewRequest request, IReadOnlyList<RecommendationView> open)
    {
        var language = request.Language;
        var model = EnrichedModels.RecommendationView;
        var template = new Block
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", "vertical")),
            Children =
            [
                ViewBlocks.Text(PropValue.Bind("labels.text"), "body") with { Action = new NavigateAction { Route = PropValue.Bind(ViewBlocks.RouteBinding) } },
                ViewBlocks.Text(PropValue.Bind("note"), "secondary"),
                new Block
                {
                    Type = "stack",
                    V = 1,
                    Props = ValueMap.Of(("axis", "horizontal")),
                    Children =
                    [
                        ViewBlocks.Button(texts.Format(language, TextKeys.ViewItemsRecommendationDismiss),
                            EntryActions.Call(model, ModelActions.Dismiss, new RefreshThen { Sections = [RecommendationsSection] }),
                            icon: "close", style: "plain"),
                        social.ReportButton(language, model, TextKeys.ViewItemsReportNoteQuestion, RecommendationsSection),
                        social.BlockButton(language, model, ModelActions.BlockSender, RecommendationsSection),
                    ],
                },
            ],
        };
        return ViewBlocks.Section(
            RecommendationsSection,
            ViewBlocks.ListOf("list", template),
            title: texts.Format(language, TextKeys.ViewItemsRecommendations),
            data: models.List(model, open, SourceLink.For("listRecommendations", "recommendations")),
            staleOn: [ClientEventTypes.Notification, ClientEventTypes.UserBlocks]);
    }
}
