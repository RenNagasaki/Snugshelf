using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Import;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /libraries/{id}/history-baseline</c> (ARCHITECTURE §7, DELETION_RULES Grundsatz 5, D19): Admin bestätigt
/// „es gibt keine Vor-Historie“, damit Historien-Regeln ohne Import scharf geschaltet werden können (Review Restplan M-7).
/// Audit <c>HistoryBaselineSet</c>. Andockstelle M3.5 Welle 0, Umsetzung Plan <c>m35-merge</c>, bis dahin 501.
/// </summary>
public static class LibraryHistoryEndpoints
{
    public static RouteGroupBuilder MapLibraryHistoryEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/libraries/{id:guid}/history-baseline", NotYet)
            .WithTags("Libraries")
            .WithName("setLibraryHistoryBaseline")
            .WithSummary("Confirm that the library has no earlier history; sets HistoryBaselineAt (default now, never later than now). 404 library.not_found, 409 library.deleting.")
            .RequireAuthorization(SnugshelfAuth.AdminPolicy)
            .Produces<HistoryBaselineView>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        return api;
    }

    private static ProblemHttpResult NotYet(Guid id, HistoryBaselineRequest? body) => ApiProblem.NotImplemented();
}
