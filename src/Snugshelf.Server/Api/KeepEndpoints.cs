using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Behalten-Markierungen (ARCHITECTURE §7 „Löschen“, DELETION_RULES §Ausnahmen, M4 Welle 0b-2, Plan <c>m4-candidates</c>).
/// Lesen fertig: <c>GET /users/me/keeps</c> (eigene, mit Notiz) und <c>GET /cleanup/keeps</c> (Admin, ohne Notiz).
/// <c>POST/DELETE /items/{id}/keep</c> füllt <c>m4-candidates</c> (Kontingent zählt aktive Markierungen ohne <c>Locked</c>,
/// Prüfung und Anlegen in einer Transaktion je User serialisiert, 409 <c>keep.quota_exceeded</c>, <c>?locked=true</c> nur
/// Admins, sonst 403 <c>keep.admin_only</c>, 404 <c>keep.not_found</c>).
/// </summary>
public static class KeepEndpoints
{
    public static RouteGroupBuilder MapKeepEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/users/me/keeps", ListOwnAsync).WithTags("Cleanup").WithName("listMyKeeps")
            .WithSummary("Own keep marks (also expired), only on items the user may see.")
            .RequireAuthorization()
            .Produces<IReadOnlyList<KeepMarkView>>().ProducesProblem(StatusCodes.Status401Unauthorized);
        api.MapGet("/cleanup/keeps", ListAllAsync).WithTags("Cleanup").WithName("listCleanupKeeps")
            .WithSummary("All keep marks with user, without the users' notes (limit 1 to 500, default 100).")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<IReadOnlyList<KeepMarkView>>();
        api.MapPost("/items/{id:guid}/keep", (Guid id, KeepRequest request) => CleanupRuleEndpoints.Stub()).WithTags("Cleanup").WithName("keepItem")
            .WithSummary("Keep an item (own mark); admins set the admin lock with locked = true. 409 keep.quota_exceeded, 403 keep.admin_only.")
            .RequireAuthorization()
            .Produces<KeepMarkView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        api.MapDelete("/items/{id:guid}/keep", (Guid id, bool? locked) => CleanupRuleEndpoints.Stub()).WithTags("Cleanup").WithName("unkeepItem")
            .WithSummary("Remove the own mark, or with locked = true (admins) the admin lock. 404 keep.not_found.")
            .RequireAuthorization()
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<KeepMarkView>>, ProblemHttpResult>> ListOwnAsync(
        ClaimsPrincipal user, ItemService items, CleanupQueries queries, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        return TypedResults.Ok(await queries.ListOwnKeepsAsync(viewer, cancellationToken));
    }

    private static async Task<Ok<IReadOnlyList<KeepMarkView>>> ListAllAsync(Guid? itemId, int? limit, CleanupQueries queries, CancellationToken cancellationToken) =>
        TypedResults.Ok(await queries.ListAllKeepsAsync(itemId, limit, cancellationToken));
}
