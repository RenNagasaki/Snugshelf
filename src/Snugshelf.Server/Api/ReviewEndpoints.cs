using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Items;
using Snugshelf.Data.Social;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>Body of <c>PUT /items/{id}/reviews/me</c>.</summary>
public sealed record ReviewInput(string? Text);

/// <summary>
/// Reviews of movies and shows (D155 (f)): everyone who sees the title reads them, users that are neither guests nor
/// disabled write one each, the author edits and deletes it, admins delete any.
/// </summary>
public static class ReviewEndpoints
{
    public static RouteGroupBuilder MapReviewEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var reviews = api.MapGroup("/items/{id:guid}/reviews").WithTags("Reviews").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        reviews.MapGet("/", ListAsync)
            .WithName("listItemReviews")
            .Produces(StatusCodes.Status304NotModified)
            .WithSummary("The reviews of a movie or show, newest first, each with the author, the author's own rating (0 to 100) and the dates. "
                + "canWrite = the caller may write a review (not a guest, not disabled).")
            .WithDescription("404 item.not_found: unknown or not visible. 400 review.kind_unsupported: not a movie or show.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
        reviews.MapPut("/me", SaveAsync)
            .WithName("saveOwnItemReview")
            .WithSummary($"Write or replace the own review of a movie or show. The text is trimmed and holds 1 to {Core.Entities.ItemReview.MaxTextLength} characters.")
            .WithDescription("400 review.text_invalid: empty or too long. 400 review.kind_unsupported: not a movie or show. "
                + "403 review.forbidden: guests and disabled users. 404 item.not_found: unknown or not visible.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        reviews.MapDelete("/me", DeleteOwnAsync)
            .WithName("deleteOwnItemReview")
            .WithSummary("Delete the own review of a title.")
            .WithDescription("404 review.not_found: no own review. 404 item.not_found: unknown or not visible.")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        api.MapDelete("/reviews/{id:guid}", DeleteAsync).WithTags("Reviews")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("deleteItemReview")
            .WithSummary("Delete any review (admins).")
            .WithDescription("404 review.not_found: unknown review.")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<ItemReviewList>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, ReviewService reviews, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await reviews.ListAsync(viewer, id, cancellationToken);
        return result.Value is { } list ? ImageEtag.Cached(context, list) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<ItemReviewView>, ProblemHttpResult>> SaveAsync(
        Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReviewInput? request, ClaimsPrincipal user, ItemService items, ReviewService reviews,
        CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return Answer(await reviews.SaveOwnAsync(viewer, id, request?.Text, cancellationToken));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteOwnAsync(
        Guid id, ClaimsPrincipal user, ItemService items, ReviewService reviews, CancellationToken cancellationToken)
    {
        if (await ViewerAsync(user, items, cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await reviews.DeleteOwnAsync(viewer, id, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : ApiProblem.Create(result.Status, result.Code, result.Message!);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(Guid id, ReviewService reviews, CancellationToken cancellationToken)
    {
        var result = await reviews.DeleteAsync(id, cancellationToken);
        return result.Code is null ? TypedResults.NoContent() : ApiProblem.Create(result.Status, result.Code, result.Message!);
    }

    internal static async Task<ItemViewer?> ViewerAsync(ClaimsPrincipal user, ItemService items, CancellationToken cancellationToken) =>
        SnugshelfClaims.UserId(user) is { } userId ? await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) : null;

    private static Results<Ok<T>, ProblemHttpResult> Answer<T>(SocialResult<T> result) =>
        result.Value is { } value ? TypedResults.Ok(value) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
}
