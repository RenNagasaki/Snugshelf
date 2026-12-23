using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary><c>GET /admin/content</c> (D155 (8)): the admin content overview of movies and shows per library, policy <c>admin</c>.</summary>
public static class AdminContentEndpoints
{
    public static RouteGroupBuilder MapAdminContentEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/admin/content", ListAsync)
            .WithTags("Items")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .WithName("listAdminContent")
            .WithSummary("Admin content overview (D155): movies and shows that are not removed, of one library (libraryId) or of all, with poster, title, year, match state, catalogue id (catalogueId, tmdb:603: the external id of the first registered catalogue provider with a valid key) and added date. Fix a row with POST /items/{id}/match.")
            .WithDescription("matchState: unmatched (no external id of an identity key of a provider in the library's effective metadata provider list, the rule of listUnmatchedItems), matched (id from the scan or the refresh), manual (fix-match, external ids locked). query searches the folded titles (title, original and sort title). unmatched=true keeps only unmatched rows. sort = title|year|matchState|catalogueId|addedAt (default title), desc; rows without a value come last in both directions. page from 1, pageSize 1 to 200 (default 50); total counts every matching row. 400 item.field_invalid. 404 library.not_found.")
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<AdminContentPage>, StatusCodeHttpResult, ProblemHttpResult>> ListAsync(
        HttpContext context, ClaimsPrincipal user, AdminContentService service, Guid? libraryId, string? query, bool? unmatched, string? sort, bool? desc, int? page,
        int? pageSize, CancellationToken cancellationToken)
    {
        var parsedSort = AdminContentSort.Title;
        if (!string.IsNullOrEmpty(sort) && (!Enum.TryParse(sort, ignoreCase: true, out parsedSort) || !Enum.IsDefined(parsedSort) || int.TryParse(sort, out _)))
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ItemErrors.FieldInvalid, $"Unknown sort '{sort}'.",
                text: ProblemText.Of("problems.item.field_invalid.admin_content_sort", ("sort", sort)));
        var request = new AdminContentQuery(libraryId, query, unmatched ?? false, parsedSort, desc ?? false, page ?? 1, pageSize ?? AdminContentService.DefaultPageSize);
        var result = await service.ListAsync(SnugshelfClaims.UserId(user) ?? Guid.Empty, request, cancellationToken);
        return result.Value is { } value ? ImageEtag.Cached(context, value) : ApiProblem.From(result);
    }
}
