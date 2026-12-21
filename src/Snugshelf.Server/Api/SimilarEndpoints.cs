using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Similar;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /items/{id}/similar</c> (<c>getSimilarItems</c>, decision 2026-12-16) for signed-in users.</summary>
public static class SimilarEndpoints
{
    public static RouteGroupBuilder MapSimilarEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/items/{id:guid}/similar", SimilarAsync)
            .WithTags("Items")
            .WithName("getSimilarItems")
            .WithSummary("Library titles similar to a movie or show: the similar titles the catalogue provider of the item's catalogue id names (TMDB: its recommendations, first page) that the user sees on a shelf as item cards of the same kind, without the item itself, one card per catalogue id, in provider order, at most 20. ETag over the content.")
            .WithDescription("Empty (200) for seasons, episodes, clips, items without a catalogue id and items whose catalogue provider is not active. Provider answers are cached for 30 minutes per title and server language. 404 item.not_found (unknown or not visible). 409 feature.unavailable: no catalogue provider is active (ADDONS.md 9.2; an unconfigured TMDB answered 503 before D169). 503 metadata.provider_unavailable: the provider did not answer.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<ItemCard>>, StatusCodeHttpResult, ProblemHttpResult>> SimilarAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, SimilarItemsService similar, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await similar.GetAsync(viewer, id, cancellationToken);
        if (result.Value is not { } cards)
            return ApiProblem.Create(result.Status, result.Code!, result.Message!);
        return ImageEtag.OkOrNotModified(context, cards).Result switch
        {
            Ok<IReadOnlyList<ItemCard>> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
