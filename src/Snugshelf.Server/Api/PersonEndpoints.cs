using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /people/{id}</c> (D124): Seite einer Person für angemeldete User, nur sichtbare Filme und Serien.</summary>
public static class PersonEndpoints
{
    public static RouteGroupBuilder MapPersonEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/people/{id:guid}", GetAsync)
            .WithTags("People")
            .WithName("getPerson")
            .WithSummary("A person with signed photoUrl and the visible movies and shows they act in (an episode role counts for its show), newest year first, then by sort title. ETag over the content.")
            .WithDescription("404 person.not_found: unknown person or no visible movie or show.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<PersonView>, StatusCodeHttpResult, ProblemHttpResult>> GetAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, PersonService people, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await people.GetAsync(viewer, id, cancellationToken);
        if (result.Value is not { } person)
            return ApiProblem.Create(result.Status, result.Code!, result.Message!);
        return ImageEtag.OkOrNotModified(context, person).Result switch
        {
            Ok<PersonView> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
