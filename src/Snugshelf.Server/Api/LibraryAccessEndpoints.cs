using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Api;

public sealed record LibraryAccessRequest(IReadOnlyList<Guid>? LibraryIds);

/// <summary><c>GET/PUT /users/{id}/libraries</c>: Bibliotheken eines Users (D10, M1), nur Admins.</summary>
public static class LibraryAccessEndpoints
{
    public static RouteGroupBuilder MapLibraryAccessEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var access = api.MapGroup("/users/{id:guid}/libraries").WithTags("Admin").RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
        access.MapGet("/", GetAsync)
            .WithName("getUserLibraries")
            .WithSummary("Libraries a user may see. Admins see all libraries regardless of this list.");
        access.MapPut("/", SetAsync)
            .WithName("setUserLibraries")
            .WithSummary("Replace the libraries a user may see. A change is written to the security audit (LibraryAccessChanged).")
            .WithDescription("400 library.not_found: an id is unknown or the library is being deleted.")
            .ProducesProblem(StatusCodes.Status400BadRequest);
        return api;
    }

    private static async Task<Results<Ok<LibraryAccessView>, ProblemHttpResult>> GetAsync(
        Guid id, LibraryAccessService access, CancellationToken cancellationToken) =>
        await access.GetAsync(id, cancellationToken) is { } view ? TypedResults.Ok(view) : UserNotFound();

    private static async Task<Results<Ok<LibraryAccessView>, ProblemHttpResult>> SetAsync(
        Guid id, LibraryAccessRequest request, ClaimsPrincipal user, HttpContext context, LibraryAccessService access, CancellationToken cancellationToken)
    {
        var actorId = SnugshelfClaims.UserId(user) ?? Guid.Empty;
        var (view, known) = await access.SetAsync(actorId, id, request.LibraryIds ?? [], context.Connection.RemoteIpAddress?.ToString(), cancellationToken);
        if (!known)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, LibraryService.NotFoundCode, "Unknown library.",
                text: ProblemText.Of("problems.library.not_found.access_unknown"));
        return view is null ? UserNotFound() : TypedResults.Ok(view);
    }

    private static ProblemHttpResult UserNotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.UserNotFound, "User not found.");
}
