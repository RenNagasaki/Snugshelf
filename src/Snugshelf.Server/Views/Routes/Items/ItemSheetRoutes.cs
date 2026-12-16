using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;

namespace Snugshelf.Server.Views.Routes.Items;

/// <summary>
/// <c>item/{id}/recommend</c> (sheet, VIEWS.md 8.2): a <c>form</c> with the recipients (<c>multiSelect</c>, options from
/// <c>listRecommendationRecipients</c>, users who already have the caller's recommendation marked) and a note, submitted
/// to <c>sendRecommendation</c>; an empty state when nobody else sees the title. 404 for an item the viewer does not see
/// or that cannot be recommended (no movie or show, no TMDB id).
/// </summary>
public sealed class RecommendSheetRoute(ItemService items, RecommendationService recommendations, IServerTexts texts) : IViewRoute
{
    public const string FormSection = "form";

    public string Pattern => "item/{id:guid}/recommend";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        if (await items.GetAsync(request.Viewer, request.Id(), cancellationToken).ConfigureAwait(false) is not { } item
            || (await recommendations.ItemTargetAsync(request.Viewer, item.Id, cancellationToken).ConfigureAwait(false)).Value is not { } target)
        {
            return null;
        }

        var recipients = await recommendations.RecipientsAsync(request.Viewer, target, cancellationToken).ConfigureAwait(false);
        var title = texts.Format(language, TextKeys.ViewItemsRecommendTitle, new Dictionary<string, object?> { ["title"] = item.Title });
        if (recipients.Count == 0)
        {
            var empty = ViewBlocks.Section(FormSection, ViewBlocks.EmptyState(texts.Format(language, TextKeys.ViewItemsRecommendNone)));
            return request.Document(title, ViewKind.Sheet, [empty]);
        }

        var options = recipients.Select(r => new FieldOption
        {
            Value = r.User.Id.ToString(),
            Label = r.AlreadyRecommended
                ? texts.Format(language, TextKeys.ViewItemsRecommendAlready, new Dictionary<string, object?> { ["name"] = r.User.Name })
                : r.User.Name,
        }).ToList();
        var fields = new List<Block>
        {
            FormBlocks.Field("multiSelect", new FieldProps { Name = "userIds", Label = texts.Format(language, TextKeys.ViewItemsRecommendRecipients), Required = true, Options = options }),
            FormBlocks.Field("textField", new FieldProps { Name = "note", Label = texts.Format(language, TextKeys.ViewItemsRecommendNote), MaxLength = Recommendation.MaxNoteLength }),
        };
        var form = FormBlocks.Form(
            fields,
            new JsonObject { ["itemId"] = item.Id.ToString(), ["userIds"] = new JsonArray(), ["note"] = string.Empty },
            new SubmitAction { Operation = "sendRecommendation", Method = "POST", Url = SourceLink.Api("recommendations"), Then = new BackThen() });
        form = ItemForms.Submit(form, texts.Format(language, TextKeys.ViewItemsRecommendSend));
        return request.Document(title, ViewKind.Sheet, [ViewBlocks.Section(FormSection, form)]);
    }
}

/// <summary>
/// <c>item/{id}/review</c> (sheet, VIEWS.md 8.2): the own rating (<c>ratingControl</c> submitted to <c>setItemState</c>),
/// the own review text submitted to <c>saveOwnItemReview</c> and, when one exists, delete it through
/// <c>deleteOwnItemReview</c>. Sources: <c>listItemReviews</c> (own entry, write right), <c>getItem</c> (own rating).
/// 404 for an item the viewer does not see, a kind without reviews or a user who may not write.
/// </summary>
public sealed class ReviewSheetRoute(ItemService items, ReviewService reviews, IServerTexts texts) : IViewRoute
{
    public const string RatingSection = "rating";
    public const string TextSection = "text";
    public const string DeleteSection = "delete";

    private const int Stars = 5;

    public string Pattern => "item/{id:guid}/review";

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);
        if (await items.GetAsync(request.Viewer, request.Id(), cancellationToken).ConfigureAwait(false) is not { } item
            || (await reviews.ListAsync(request.Viewer, item.Id, cancellationToken).ConfigureAwait(false)).Value is not { CanWrite: true } list)
        {
            return null;
        }

        var own = list.Items.FirstOrDefault(r => r.Author.Id == request.UserId);
        var stars = Enumerable.Range(1, Stars).Select(n => new FieldOption
        {
            Value = (n * 100 / Stars).ToString(System.Globalization.CultureInfo.InvariantCulture),
            Label = texts.Format(language, TextKeys.ViewItemsRatingStars, new Dictionary<string, object?> { ["count"] = n }),
        }).ToList();
        var ratingValues = new JsonObject { ["rating"] = item.UserState.Rating };
        var rating = FormBlocks.Form(
            [FormBlocks.Field("ratingControl", new FieldProps { Name = "rating", Label = Text(TextKeys.ViewItemsRating), Min = 0, Max = 100, Options = stars })],
            ratingValues,
            new SubmitAction { Operation = "setItemState", Method = "PUT", Url = SourceLink.Api($"items/{item.Id}/state"), Then = new RefreshThen { Sections = [RatingSection] } });
        rating = ItemForms.Submit(rating, Text(TextKeys.ViewItemsRatingSave));

        var textForm = FormBlocks.Form(
            [FormBlocks.Field("textField", new FieldProps { Name = "text", Label = Text(TextKeys.ViewItemsReviewOwn), Required = true, MaxLength = ItemReview.MaxTextLength })],
            new JsonObject { ["text"] = own?.Text ?? string.Empty },
            new SubmitAction { Operation = "saveOwnItemReview", Method = "PUT", Url = SourceLink.Api($"items/{item.Id}/reviews/me"), Then = new BackThen() });
        textForm = ItemForms.Submit(textForm, Text(TextKeys.ViewItemsSave));

        var sections = new List<ViewSection>
        {
            ViewBlocks.Section(RatingSection, rating, staleOn: [$"{Core.Events.ClientEventTypes.ItemState}:{item.Id}"]),
            ViewBlocks.Section(TextSection, textForm),
        };
        if (own is not null)
        {
            var delete = ViewBlocks.Button(
                Text(TextKeys.ViewItemsReviewDelete),
                new CallAction
                {
                    Operation = "deleteOwnItemReview",
                    Method = "DELETE",
                    Url = SourceLink.Api($"items/{item.Id}/reviews/me"),
                    Confirm = new ActionConfirm
                    {
                        Message = Text(TextKeys.ViewItemsReviewDeleteQuestion),
                        ConfirmLabel = Text(TextKeys.ViewItemsConfirmDelete),
                        Destructive = true,
                    },
                    Then = new BackThen(),
                },
                icon: "delete",
                style: "destructive");
            sections.Add(ViewBlocks.Section(DeleteSection, delete));
        }

        var title = Text(own is null ? TextKeys.ViewItemsReviewWrite : TextKeys.ViewItemsReviewEdit);
        return request.Document(title, ViewKind.Sheet, sections);
    }
}
