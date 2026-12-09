using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /people/{id}</c> (D124) and <c>GET /people/{id}/titles</c> (D149) for signed-in users.</summary>
public static class PersonEndpoints
{
    public static RouteGroupBuilder MapPersonEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/people/{id:guid}", GetAsync)
            .WithTags("People")
            .WithName("getPerson")
            .WithSummary("A person with signed photoUrl and the visible movies and shows they act in, direct or write (one entry per item, an episode credit counts for its show), newest year first, then by sort title. ETag over the content.")
            .WithDescription("404 person.not_found: unknown person, or no visible movie or show unless Discover has seen the person (TMDB id and discoverSeenAt set, then items is empty).")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("/people/{id:guid}/titles", TitlesAsync)
            .WithTags("People")
            .WithName("getPersonTitles")
            .WithSummary("The person's TMDB movies and shows (cast plus crew in Directing or Writing) as Discover entries with itemId, watchlist and availability: without adult titles and talk or news shows, one entry per kind and TMDB id, newest year first (no year last), then title, at most 200. Empty for a person without a TMDB id. ETag over the content.")
            .WithDescription("404 person.not_found by the rule of getPerson. 503 metadata.provider_unavailable: TMDB not configured or not reachable.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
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

    private static async Task<Results<Ok<IReadOnlyList<DiscoverEntry>>, StatusCodeHttpResult, ProblemHttpResult>> TitlesAsync(
        Guid id, HttpContext context, ClaimsPrincipal user, ItemService items, PersonService people, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await people.TitlesAsync(viewer, id, cancellationToken);
        if (result.Value is not { } titles)
            return ApiProblem.Create(result.Status, result.Code!, result.Message!);
        return ImageEtag.OkOrNotModified(context, titles).Result switch
        {
            Ok<IReadOnlyList<DiscoverEntry>> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
