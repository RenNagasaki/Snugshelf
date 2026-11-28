using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.People;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Search;

namespace Snugshelf.Server.Api;

/// <summary>
/// Treffer der Suche je Gruppe (D124): <see cref="Items"/> Filme und Serien, <see cref="Episodes"/> Episoden,
/// <see cref="People"/> Personen mit einer Rolle in einem sichtbaren Film oder einer sichtbaren Serie. <c>limit</c> gilt je Gruppe.
/// </summary>
public sealed record SearchResult(IReadOnlyList<ItemCard> Items, IReadOnlyList<ItemCard> Episodes, IReadOnlyList<PersonHit> People);

/// <summary>
/// <c>GET /search?q=&amp;limit=</c> (ARCHITECTURE §7 „Suche“, M2 Welle 0b): Treffer aus <c>ISearchIndex</c> verknüpft mit
/// <c>VisibleItemsFor</c> (<see cref="ItemSearch"/>), Karten über <c>ItemService.CardsAsync</c>, <c>ETag</c> über
/// <see cref="ImageEtag"/>, Rate-Limit-Policy <c>search</c> (Plan <c>m2-search</c>).
/// </summary>
public static class SearchEndpoints
{
    /// <summary><c>q</c> nach Trim nicht 2 bis 100 Zeichen.</summary>
    public const string QueryInvalidCode = "search.query_invalid";

    public static RouteGroupBuilder MapSearchEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/search", Search)
            .WithTags("Search")
            .WithName("search")
            .WithSummary("Search what the user may see (prefix per word, accents ignored): items = movies and shows, episodes = episodes (by title, original title and sort title), people = persons whose name matches and who act in a visible movie or show (itemCount, an episode role counts for its show; sorted by itemCount, then name). limit per group, default 20, at most 50. ETag over the content.")
            .WithDescription("400 search.query_invalid (q not 2 to 100 characters). 429 request.rate_limited (policy search).")
            .RequireAuthorization()
            .RequireRateLimiting(RateLimitPolicies.Search)
            .Produces<SearchResult>()
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static async Task<Results<Ok<SearchResult>, StatusCodeHttpResult, ProblemHttpResult>> Search(
        HttpContext context, ClaimsPrincipal user, ItemService items, PersonService people, IDbContextFactory<SnugshelfDbContext> contexts, IDatabaseProvider provider,
        string? q, int? limit, CancellationToken cancellationToken)
    {
        if (ItemSearch.ValidQuery(q) is not { } query)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, QueryInvalidCode,
                $"The search term must be {ItemSearch.MinQueryLength} to {ItemSearch.MaxQueryLength} characters long.");
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var max = ItemSearch.Limit(limit);
        List<Guid> topIds;
        List<Guid> episodeIds;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
        {
            var index = provider.CreateSearchIndex();
            topIds = await ItemSearch.FindAsync(db, index, viewer, query, max, episodes: false, cancellationToken);
            episodeIds = await ItemSearch.FindAsync(db, index, viewer, query, max, episodes: true, cancellationToken);
        }
        var result = new SearchResult(
            await items.CardsAsync(viewer, topIds, cancellationToken),
            await items.CardsAsync(viewer, episodeIds, cancellationToken),
            await people.SearchAsync(viewer, query, max, cancellationToken));
        return ImageEtag.OkOrNotModified(context, result).Result switch
        {
            Ok<SearchResult> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
