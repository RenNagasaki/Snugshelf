using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

public sealed record SearchResult(IReadOnlyList<ItemCard> Items);

/// <summary>
/// <c>GET /search?q=&amp;limit=</c> (ARCHITECTURE §7 „Suche“, M2 Welle 0b): Treffer aus <c>ISearchIndex</c> verknüpft mit
/// <c>VisibleItemsFor</c>, Rate-Limit-Policy <c>search</c>. Umsetzung Plan <c>m2-search</c>, bis dahin 501.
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
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult Search(string? q, int? limit) => ApiProblem.NotImplemented();
}
