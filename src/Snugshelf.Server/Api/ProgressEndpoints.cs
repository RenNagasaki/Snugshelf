using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>POST /sessions/{id}/progress</c> (D81, H-1), vollständig in Welle 0: erst <see cref="ISessionRegistry.ReportProgressAsync"/>
/// (Aktivität, Pause, Position über den Schreibpuffer, <c>m3-sessions</c>), dann jeder <see cref="IPlaybackProgressSink"/>
/// (<c>UserItemState</c>, Gesehen-Schwelle, Event <c>progress</c>, <c>m3-progress</c>). Nur der eigene User, fremde → 404.
/// Eine beendete Session antwortet 200 mit <c>state=ended</c>, ohne Sinks.
/// </summary>
public static class ProgressEndpoints
{
    public static RouteGroupBuilder MapProgressEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/sessions/{id:guid}/progress", ReportAsync)
            .WithTags("Playback")
            .WithName("reportProgress")
            .WithSummary("Report position and pause every 10 s, on pause, seek and before stop. Answers the session state.")
            .WithDescription("400 request.invalid: negative position. 404 playback.session_not_found.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        return api;
    }

    private static async Task<Results<Ok<SessionView>, ProblemHttpResult>> ReportAsync(Guid id, ProgressRequest request, ClaimsPrincipal user,
        ISessionRegistry registry, IEnumerable<IPlaybackProgressSink> sinks, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        if (request.PositionTicks < 0)
            return ApiProblem.Create(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "positionTicks must not be negative.",
                text: ProblemText.Of("problems.request.invalid.playback_position_negative"));
        var result = await registry.ReportProgressAsync(id, userId, request.PositionTicks, request.Paused, cancellationToken);
        if (result.Value is not { } view)
            return PlaybackProblems.From(result.Failure!);
        if (view.State != SessionState.Ended)
        {
            var progress = new PlaybackProgress(id, userId, view.ItemId, registry.Find(id)?.MediaVersionId, request.PositionTicks, request.Paused, Stopped: false);
            foreach (var sink in sinks)
                await sink.OnProgressAsync(progress, cancellationToken);
        }
        return TypedResults.Ok(view);
    }
}
