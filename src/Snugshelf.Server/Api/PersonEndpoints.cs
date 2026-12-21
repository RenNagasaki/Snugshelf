using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Snugshelf.Metadata.Discover;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /people/{id}</c> (D124) and <c>GET /people/{id}/titles</c> (D149) for signed-in users, <c>GET /people/{id}/photo</c> (D162) with <c>st</c>.</summary>
public static class PersonEndpoints
{
    public static RouteGroupBuilder MapPersonEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/people/{id:guid}", GetAsync)
            .WithTags("People")
            .WithName("getPerson")
            .WithSummary("A person with signed photoUrl and the visible movies and shows they act in, direct or write (one entry per item, an episode credit counts for its show), newest year first, then by sort title. ETag over the content.")
            .WithDescription("404 person.not_found: unknown person, or no visible movie or show unless Discover has seen the person (a catalogue provider key and catalogueSeenAt set, then items is empty).")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        api.MapGet("/people/{id:guid}/titles", TitlesAsync)
            .WithTags("People")
            .WithName("getPersonTitles")
            .WithSummary("The person's movies and shows from the catalogue provider of the person (Person.ProviderId; TMDB: cast plus crew in Directing or Writing, without adult titles and talk or news shows) as Discover entries with itemId, watchlist and availability: one entry per kind and catalogue id, newest year first (no year last), then title, at most 200. Empty for a person without a catalogue key or whose provider is not active. ETag over the content.")
            .WithDescription("404 person.not_found by the rule of getPerson. 409 feature.unavailable: no catalogue provider is active (ADDONS.md 9.2; an unconfigured TMDB answered 503 before D169). 503 metadata.provider_unavailable: the person's provider did not answer.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        api.MapGet("/people/{id:guid}/photo", PhotoAsync)
            .WithTags("People")
            .WithName("getPersonPhoto")
            .WithSummary("Photo of a person from the image cache in a fixed width (160, 320, 640, 1280, 1920, others round up; never wider than the stored original), format webp (default) or jpeg (avif is served as webp). Use photoUrl as given, needs st, no header. A photo not in the cache yet is fetched from TMDB once.")
            .WithDescription("401 media.token_invalid, media.token_expired. 400 image.width_invalid, image.format_invalid. 404 person.not_found: unknown person or no credit on an item the user sees; image.not_found: the person has no photo. 502 metadata.provider_unavailable: TMDB did not deliver the photo (remembered for 10 minutes per photo).")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .Produces(StatusCodes.Status200OK, contentType: "image/webp")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway);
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

    private static async Task<Results<PhysicalFileHttpResult, ProblemHttpResult>> PhotoAsync(
        Guid id, int? w, string? format, string? st, HttpContext context, PersonPhotoService photos, TimeProvider time, CancellationToken cancellationToken)
    {
        var result = await photos.GetAsync(id, st, w, format, cancellationToken);
        if (result.File is not { } file)
            return ApiProblem.Create(result.Status, result.Code!, result.Message!);
        // Cached only while the token in the URL is valid (ARCHITECTURE section 7 "Caching").
        var seconds = Math.Max(0, (long)(file.ExpiresAt - time.GetUtcNow()).TotalSeconds);
        context.Response.Headers.CacheControl = $"private, max-age={seconds.ToString(CultureInfo.InvariantCulture)}";
        return TypedResults.PhysicalFile(file.Path, file.ContentType, entityTag: new EntityTagHeaderValue(file.ETag));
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
