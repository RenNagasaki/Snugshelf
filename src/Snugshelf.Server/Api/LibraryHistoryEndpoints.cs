using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Snugshelf.Core.Problems;
using Snugshelf.Import;
using Snugshelf.Import.Runs;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /libraries/{id}/history-baseline</c> (ARCHITECTURE §7, DELETION_RULES Grundsatz 5, D19): Admin bestätigt
/// „es gibt keine Vor-Historie“, damit Historien-Regeln ohne Import scharf geschaltet werden können (Review Restplan M-7).
/// Audit <c>HistoryBaselineSet</c> (<c>via: library</c>), Umsetzung Plan <c>m35-merge</c> in <c>ImportRunService</c>.
/// </summary>
public static class LibraryHistoryEndpoints
{
    public static RouteGroupBuilder MapLibraryHistoryEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/libraries/{id:guid}/history-baseline", SetAsync)
            .WithTags("Libraries")
            .WithName("setLibraryHistoryBaseline")
            .WithSummary("Confirm that the library has no earlier history; sets HistoryBaselineAt (default now, never later than now). 400 request.invalid, 404 library.not_found, 409 library.deleting.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
        return api;
    }

    private static async Task<Results<Ok<HistoryBaselineView>, ProblemHttpResult>> SetAsync(
        Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] HistoryBaselineRequest? body,
        ClaimsPrincipal user,
        ImportRunService runs,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } actorId)
            return ApiProblem.NotSignedIn();
        var (outcome, view) = await runs.SetLibraryBaselineAsync(id, body?.At, actorId, cancellationToken);
        return outcome switch
        {
            LibraryBaselineOutcome.Set => TypedResults.Ok(view!),
            LibraryBaselineOutcome.NotFound => ApiProblem.Create(StatusCodes.Status404NotFound, LibraryService.NotFoundCode, "The library does not exist.",
                text: ProblemText.Of("problems.library.not_found.admin")),
            LibraryBaselineOutcome.Deleting => ApiProblem.Create(StatusCodes.Status409Conflict, LibraryService.DeletingCode, "The library is being deleted.",
                text: ProblemText.Of("problems.library.deleting.admin")),
            _ => ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The baseline must not be in the future.",
                text: ProblemText.Of("problems.request.invalid.libraries_baseline_future")),
        };
    }
}
