using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Metadata;
using Snugshelf.Data.Home;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Surprise;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /surprise</c>: "Ueberrasch mich" on For you and the library Start tab (D155, <see cref="SurpriseService"/>).</summary>
public static class SurpriseEndpoints
{
    public static RouteGroupBuilder MapSurpriseEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/surprise", SurpriseAsync)
            .WithTags("Home")
            .WithName("getSurprise")
            .WithSummary("One random visible movie or show matching the filters as an item card, 204 when none matches.")
            .WithDescription("Candidates are the visible movies and the shows with a visible episode of the caller's home libraries (no clips or "
                + "YouTube libraries); libraryId limits them to one library (an invisible one gives 204). genre matches like the grid filter; "
                + "maxRuntime (1 to 1440 minutes) compares a movie's runtime (or its longest version) and a show's episode runtime (lower median "
                + "of its visible episodes); maxAgeRating (0, 6, 12, 16, 18) compares the effective age rating; unwatched=true keeps titles the "
                + "caller has not watched (a show while one visible episode is unwatched); minRating (0 to 10) compares rating / 10. A set "
                + "limit drops titles without that value. seed (any int32) makes the pick repeatable while the candidates stay the same, without "
                + "it the server draws one. 400 item.field_invalid for a value out of range; a value of the wrong type gets the framework's 400 without code.")
            .RequireAuthorization()
            .Produces<ItemCard>()
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<ItemCard>, StatusCodeHttpResult, NoContent, ProblemHttpResult>> SurpriseAsync(
        HttpContext context, ClaimsPrincipal user, ItemService items, SurpriseService surprise, IHomeSeedSource seeds, CancellationToken cancellationToken,
        Guid? libraryId = null, string? genre = null, int? maxRuntime = null, int? maxAgeRating = null, bool? unwatched = null,
        double? minRating = null, int? seed = null)
    {
        var filter = new SurpriseFilter(libraryId, string.IsNullOrWhiteSpace(genre) ? null : genre, maxRuntime, maxAgeRating, unwatched ?? false, minRating);
        if (filter.Validate() is { } invalid)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, invalid.Message, text: invalid.Text);
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        if (await surprise.PickAsync(viewer, filter, seed ?? seeds.Next(), cancellationToken) is not { } card)
            return TypedResults.NoContent();
        return ImageEtag.OkOrNotModified(context, card).Result switch
        {
            Ok<ItemCard> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
