using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Cleanup.Candidates;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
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
            .WithSummary("All keep marks with user, without the users' notes, newest first, cursor paging (limit 1 to 500, default 100). 400 item.cursor_invalid.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<KeepMarkPage>().ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapPost("/items/{id:guid}/keep", KeepAsync).WithTags("Cleanup").WithName("keepItem")
            .WithSummary("Keep an item (own mark); admins set the admin lock with locked = true. 409 keep.quota_exceeded, 403 keep.admin_only.")
            .RequireAuthorization()
            .Produces<KeepMarkView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status501NotImplemented);
        api.MapDelete("/items/{id:guid}/keep", UnkeepAsync).WithTags("Cleanup").WithName("unkeepItem")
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

    /// <summary>Plan <c>m4-candidates</c>: <see cref="KeepService.KeepAsync"/>.</summary>
    private static async Task<Results<Ok<KeepMarkView>, ProblemHttpResult>> KeepAsync(
        Guid id, KeepRequest request, ClaimsPrincipal user, ItemService items, KeepService keeps, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await keeps.KeepAsync(viewer, id, request, cancellationToken);
        return result.Outcome == KeepOutcome.Ok ? TypedResults.Ok(result.Mark!) : Problem(result);
    }

    /// <summary>Plan <c>m4-candidates</c>: <see cref="KeepService.UnkeepAsync"/>.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> UnkeepAsync(
        Guid id, bool? locked, ClaimsPrincipal user, ItemService items, KeepService keeps, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId
            || await items.ViewerAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is not { } viewer)
            return ApiProblem.NotSignedIn();
        var result = await keeps.UnkeepAsync(viewer, id, locked == true, cancellationToken);
        return result.Outcome == KeepOutcome.Ok ? TypedResults.NoContent() : Problem(result);
    }

    /// <summary>The problem of a failed keep call: status and code by outcome, the English title as before, the service's text when it has one.</summary>
    private static ProblemHttpResult Problem(KeepResult result)
    {
        var (status, code, title) = result.Outcome switch
        {
            KeepOutcome.ItemNotFound => (StatusCodes.Status404NotFound, ItemErrors.NotFound, "The item does not exist."),
            KeepOutcome.KeepNotFound => (StatusCodes.Status404NotFound, CleanupErrors.KeepNotFound, "There is no such keep mark."),
            KeepOutcome.AdminOnly => (StatusCodes.Status403Forbidden, CleanupErrors.KeepAdminOnly, "Only admins set or remove the admin lock."),
            KeepOutcome.QuotaExceeded => (StatusCodes.Status409Conflict, CleanupErrors.KeepQuotaExceeded, "The keep quota is used up."),
            _ => (StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The note is too long or the expiry lies in the past."),
        };
        return result.Text is { } text ? ApiProblem.Create(status, code, title, text: text) : ApiProblem.Create(status, code, title);
    }

    private static async Task<Results<Ok<KeepMarkPage>, ProblemHttpResult>> ListAllAsync(
        Guid? itemId, string? cursor, int? limit, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.ListAllKeepsAsync(itemId, cursor, limit, cancellationToken) is { } page ? TypedResults.Ok(page) : CleanupCandidateEndpoints.CursorInvalid();
}
