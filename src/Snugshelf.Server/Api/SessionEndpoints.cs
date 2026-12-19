using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>GET</c>/<c>DELETE /sessions/{id}</c> (D35, D81) über <see cref="ISessionRegistry"/>: eigene Sessions, Admins jede,
/// fremde → 404. Beendete bleiben bis <c>Playback:StreamIdleHours</c> mit <c>endReason</c> abfragbar (M-6). <c>DELETE</c>
/// meldet nach dem Register einen letzten Fortschritt mit <c>stopped</c> an die <see cref="IPlaybackProgressSink"/>s (H-1).
/// </summary>
public static class SessionEndpoints
{
    public static RouteGroupBuilder MapSessionEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var sessions = api.MapGroup("/sessions").WithTags("Playback").RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        sessions.MapGet("/{id:guid}", GetAsync)
            .WithName("getSession")
            .WithSummary("State of a playback session (active, dormant, ended with endReason, blockedBy=limit). Ask after every playback error.")
            .WithDescription("404 playback.session_not_found.");
        sessions.MapDelete("/{id:guid}", StopAsync)
            .WithName("stopSession")
            .WithSummary("Stop a playback session (endReason stopped). Own sessions, admins any. Send a last progress first.")
            .WithDescription("404 playback.session_not_found.");
        return api;
    }

    private static async Task<Results<Ok<SessionView>, ProblemHttpResult>> GetAsync(Guid id, ClaimsPrincipal user, ISessionRegistry registry,
        CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        return await registry.GetAsync(id, userId, SnugshelfClaims.IsAdmin(user), cancellationToken) is { } view
            ? TypedResults.Ok(view)
            : ApiProblem.Create(StatusCodes.Status404NotFound, PlaybackErrors.SessionNotFound, "Session not found.");
    }

    private static async Task<Results<Ok<SessionView>, ProblemHttpResult>> StopAsync(Guid id, ClaimsPrincipal user, ISessionRegistry registry,
        IEnumerable<IPlaybackProgressSink> sinks, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var owner = registry.Find(id);
        var result = await registry.StopAsync(id, userId, SnugshelfClaims.IsAdmin(user), cancellationToken);
        if (result.Value is not { } view)
            return PlaybackProblems.From(result.Failure!);
        if (owner is not null)
        {
            var progress = new PlaybackProgress(id, owner.UserId, owner.ItemId, owner.MediaVersionId, owner.PositionTicks, owner.PausedSince is not null, Stopped: true);
            foreach (var sink in sinks)
                await sink.OnProgressAsync(progress, cancellationToken);
        }
        return TypedResults.Ok(view);
    }
}
