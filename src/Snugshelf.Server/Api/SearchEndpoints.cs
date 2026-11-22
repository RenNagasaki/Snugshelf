using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Search;

namespace Snugshelf.Server.Api;

public sealed record SearchResult(IReadOnlyList<ItemCard> Items);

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
            .WithSummary("Search movies, shows and episodes the user may see by title, original title and sort title (prefix per word, accents ignored). limit default 20, at most 50. ETag over the content.")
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
        HttpContext context, ClaimsPrincipal user, ItemService items, IDbContextFactory<SnugshelfDbContext> contexts, IDatabaseProvider provider,
        string? q, int? limit, CancellationToken cancellationToken)
    {
        if (ItemSearch.ValidQuery(q) is not { } query)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, QueryInvalidCode,
                $"The search term must be {ItemSearch.MinQueryLength} to {ItemSearch.MaxQueryLength} characters long.");
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        List<Guid> ids;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken))
            ids = await ItemSearch.FindAsync(db, provider.CreateSearchIndex(), viewer, query, ItemSearch.Limit(limit), cancellationToken);
        var result = new SearchResult(await items.CardsAsync(viewer, ids, cancellationToken));
        return ImageEtag.OkOrNotModified(context, result).Result switch
        {
            Ok<SearchResult> ok => ok,
            StatusCodeHttpResult notModified => notModified,
            _ => throw new InvalidOperationException("Unexpected ETag result."),
        };
    }
}
