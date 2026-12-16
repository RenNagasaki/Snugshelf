using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Data.Social;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Enrichment;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>
/// Reviews on an item view and the user-generated-content actions of VIEWS.md 8.2 (App Store guideline 1.2): every
/// foreign review and recommendation note carries "Report" and "Block user", each with a confirmation and a refresh of
/// its section, bound to the entry's <c>view.actions</c>; the enrichment leaves them out on the own review. Reviews of
/// blocked users are already left out by <see cref="ReviewService"/>.
/// </summary>
public sealed class SocialSections(ReviewService reviews, ViewModels models, IServerTexts texts)
{
    public const string ReviewsSection = "reviews";
    public const string OwnReviewSection = "own-review";

    /// <summary>The reviews of <paramref name="itemId"/> for the viewer, <c>null</c> for a kind without reviews.</summary>
    public async Task<ItemReviewList?> ReviewsAsync(ViewRequest request, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return (await reviews.ListAsync(request.Viewer, itemId, cancellationToken).ConfigureAwait(false)).Value;
    }

    /// <summary>"Write a review" or "Edit your review" opening the sheet <c>item/{id}/review</c>; <c>null</c> when the user may not write.</summary>
    public Block? ReviewButton(ViewRequest request, Guid itemId, ItemReviewList list)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(list);
        if (!list.CanWrite)
            return null;
        var key = Own(request, list) is null ? TextKeys.ViewItemsReviewWrite : TextKeys.ViewItemsReviewEdit;
        return ViewBlocks.Button(texts.Format(request.Language, key), new PresentAction { Route = $"item/{itemId}/review" }, icon: "edit");
    }

    /// <summary>
    /// The delete button of the own review and the <c>reviewList</c> of every review over <c>listItemReviews</c> (the own
    /// one included, as the operation answers it). Its template holds only report and block, so its fallback keeps them
    /// under author and text.
    /// </summary>
    public IReadOnlyList<ViewSection> ReviewSections(ViewRequest request, Guid itemId, ItemReviewList list)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(list);
        var language = request.Language;
        var sections = new List<ViewSection>();
        if (Own(request, list) is not null)
        {
            var delete = ViewBlocks.Button(
                texts.Format(language, TextKeys.ViewItemsReviewDelete),
                new CallAction
                {
                    Operation = "deleteOwnItemReview",
                    Method = "DELETE",
                    Url = SourceLink.Api($"items/{itemId}/reviews/me"),
                    Confirm = new ActionConfirm
                    {
                        Message = texts.Format(language, TextKeys.ViewItemsReviewDeleteQuestion),
                        ConfirmLabel = texts.Format(language, TextKeys.ViewItemsConfirmDelete),
                        Destructive = true,
                    },
                    Then = new ReplaceThen { Route = request.Route.Value },
                },
                icon: "delete",
                style: "destructive");
            sections.Add(ViewBlocks.Section(OwnReviewSection, delete, title: texts.Format(language, TextKeys.ViewItemsReviewOwn)));
        }

        var template = new Block
        {
            Type = "stack",
            V = 1,
            Props = ValueMap.Of(("axis", "horizontal")),
            Children =
            [
                ReportButton(language, EnrichedModels.ItemReviewView, TextKeys.ViewItemsReportReviewQuestion, ReviewsSection),
                BlockButton(language, EnrichedModels.ItemReviewView, ModelActions.BlockAuthor, ReviewsSection),
            ],
        };
        sections.Add(ViewBlocks.Section(
            ReviewsSection,
            new Block { Type = "reviewList", V = 1, Item = template },
            title: texts.Format(language, TextKeys.ViewItemsReviews),
            data: models.List(EnrichedModels.ItemReviewView, list.Items, SourceLink.For("listItemReviews", $"items/{itemId}/reviews")),
            staleOn: [ClientEventTypes.UserBlocks]));
        return sections;
    }

    /// <summary>"Report" for a list template: the entry's <c>view.actions.report</c> of <paramref name="model"/>, confirmed, then the section refreshes.</summary>
    public Block ReportButton(string language, string model, string questionKey, string section) =>
        ViewBlocks.Button(
            texts.Format(language, TextKeys.ViewItemsReport),
            EntryActions.Call(model, ModelActions.Report, new RefreshThen { Sections = [section] }, new ActionConfirm
            {
                Message = texts.Format(language, questionKey),
                ConfirmLabel = texts.Format(language, TextKeys.ViewItemsReportConfirm),
            }),
            style: "plain");

    /// <summary>"Block user" for a list template: the entry's block action <paramref name="action"/> of <paramref name="model"/>, confirmed, then the section refreshes.</summary>
    public Block BlockButton(string language, string model, string action, string section) =>
        ViewBlocks.Button(
            texts.Format(language, TextKeys.ViewItemsBlock),
            EntryActions.Call(model, action, new RefreshThen { Sections = [section] }, new ActionConfirm
            {
                Message = texts.Format(language, TextKeys.ViewItemsBlockQuestion),
                ConfirmLabel = texts.Format(language, TextKeys.ViewItemsBlockConfirm),
                Destructive = true,
            }),
            style: "plain");

    private static ItemReviewView? Own(ViewRequest request, ItemReviewList list) => list.Items.FirstOrDefault(r => r.Author.Id == request.UserId);
}
