using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>GET/POST/PUT /libraries</c> (ARCHITECTURE §7, M1 Welle 0). Lesen für alle Angemeldeten (nur sichtbare Bibliotheken),
/// Schreiben nur Admins. <c>DELETE</c>, <c>cancel-delete</c> und <c>scan</c> liegen in eigenen Dateien der Welle-1-Pläne.
/// </summary>
public static class LibraryEndpoints
{
    public static RouteGroupBuilder MapLibraryEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var libraries = api.MapGroup("/libraries").WithTags("Libraries")
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        libraries.MapGet("/", ListAsync)
            .WithName("listLibraries")
            .WithSummary("Libraries the user may see. Admins see all, with deletingAt and the deleteJobId of a running library-delete.")
            .RequireAuthorization();
        libraries.MapGet("/{id:guid}", GetAsync)
            .WithName("getLibrary")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status404NotFound);
        libraries.MapPost("/", CreateAsync)
            .WithName("createLibrary")
            .WithSummary("Create a library with one type and at least one folder.")
            .WithDescription("400 library.name_invalid, library.type_unknown, library.folders_required, library.folder_invalid, library.folder_not_found, library.rating_country_invalid, library.scan_schedule_invalid, library.arr_instance_not_found. 409 library.folder_overlap.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);
        libraries.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updateLibrary")
            .WithSummary("Change a library. folders is the complete new list, files of removed folders become missing.")
            .WithDescription("Errors as for create, plus 409 library.deleting and 409 library.busy (a scan is running).")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<IReadOnlyList<LibraryView>>, ProblemHttpResult>> ListAsync(
        ClaimsPrincipal user, LibraryService libraries, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return Unauthorized();
        return TypedResults.Ok(await libraries.ListAsync(userId, SnugshelfClaims.IsAdmin(user), cancellationToken));
    }

    private static async Task<Results<Ok<LibraryView>, ProblemHttpResult>> GetAsync(
        Guid id, ClaimsPrincipal user, LibraryService libraries, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return Unauthorized();
        return await libraries.GetAsync(id, userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is { } library
            ? TypedResults.Ok(library)
            : ApiProblem.Create(StatusCodes.Status404NotFound, LibraryService.NotFoundCode, "Library not found.");
    }

    private static async Task<Results<Created<LibraryView>, ProblemHttpResult>> CreateAsync(
        LibraryInput input, LibraryService libraries, CancellationToken cancellationToken)
    {
        var result = await libraries.CreateAsync(input, cancellationToken);
        return result.Library is { } library
            ? TypedResults.Created($"libraries/{library.Id}", library)
            : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static async Task<Results<Ok<LibraryView>, ProblemHttpResult>> UpdateAsync(
        Guid id, LibraryInput input, LibraryService libraries, CancellationToken cancellationToken)
    {
        var result = await libraries.UpdateAsync(id, input, cancellationToken);
        return result.Library is { } library ? TypedResults.Ok(library) : ApiProblem.Create(result.Status, result.Code!, result.Message!);
    }

    private static ProblemHttpResult Unauthorized() =>
        ApiProblem.Create(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized, "Not signed in.");
}
