using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// Kandidaten (ARCHITECTURE §7 „Löschen“, M4 Welle 0b-2, Plan <c>m4-candidates</c>): Liste mit Filter
/// (<c>state</c>, <c>libraryId</c>, <c>ruleId</c>, <c>itemId</c>) und Cursor, Detail. Nur Admins; User sehen
/// Kandidaten nur als Hinweis an Karte und Detailseite (<c>ItemCard.DeleteAt</c>, <c>ItemView.Cleanup</c>).
/// </summary>
public static class CleanupCandidateEndpoints
{
    public static RouteGroupBuilder MapCleanupCandidateEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var candidates = api.MapGroup("/cleanup/candidates").WithTags("Cleanup").RequireAuthorization(SnugshelfAuth.AdminPolicy);
        candidates.MapGet("/", ListAsync).WithName("listCleanupCandidates")
            .WithSummary("Candidates, newest first, cursor paging (limit 1 to 500, default 100); state is pending, kept, released, executing, deleted or failed. 400 item.cursor_invalid, request.invalid.")
            .Produces<CleanupCandidatePage>().ProducesProblem(StatusCodes.Status400BadRequest);
        candidates.MapGet("/{id:guid}", GetAsync).WithName("getCleanupCandidate")
            .WithSummary("One candidate. 404 cleanup.candidate_not_found.")
            .Produces<CleanupCandidateView>().ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    /// <summary><c>state</c> als Text wie in den Antworten (<c>pending</c>, <c>executing</c> …), unbekannt → 400 <c>request.invalid</c>.</summary>
    private static async Task<Results<Ok<CleanupCandidatePage>, ProblemHttpResult>> ListAsync(
        string? state, Guid? libraryId, Guid? ruleId, Guid? itemId, string? cursor, int? limit,
        CleanupQueries queries, CancellationToken cancellationToken)
    {
        CleanupCandidateState? parsed = null;
        if (state is not null)
        {
            if (!Enum.TryParse<CleanupCandidateState>(state, ignoreCase: true, out var value) || !Enum.IsDefined(value) || int.TryParse(state, out _))
            {
                return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "Unknown state.",
                    text: ProblemText.Of("problems.request.invalid.cleanup_candidate_state", ("states", StateNames)));
            }
            parsed = value;
        }
        return await queries.ListCandidatesAsync(parsed, libraryId, ruleId, itemId, cursor, limit, cancellationToken) is { } page
            ? TypedResults.Ok(page)
            : CursorInvalid();
    }

    private static readonly string StateNames =
        string.Join(", ", Enum.GetValues<CleanupCandidateState>().Select(s => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(s.ToString())));

    /// <summary>400 <c>item.cursor_invalid</c> für alle Cursor-Listen der Lösch-Regeln (Kandidaten, Markierungen, Papierkorb).</summary>
    internal static ProblemHttpResult CursorInvalid() =>
        ApiProblem.Create(StatusCodes.Status400BadRequest, Snugshelf.Metadata.Items.ItemService.CursorInvalidCode, "The cursor is not valid.");

    private static async Task<Results<Ok<CleanupCandidateView>, ProblemHttpResult>> GetAsync(Guid id, CleanupQueries queries, CancellationToken cancellationToken) =>
        await queries.GetCandidateAsync(id, cancellationToken) is { } candidate
            ? TypedResults.Ok(candidate)
            : ApiProblem.Create(StatusCodes.Status404NotFound, CleanupErrors.CandidateNotFound, "The candidate does not exist.");
}
