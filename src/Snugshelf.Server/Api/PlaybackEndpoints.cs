using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Playback;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.Server.Api;

/// <summary><c>POST /playback/decide</c> (PLAYBACK, D81): Route zu <see cref="DecideFlow"/>, der Ablauf liegt dort.</summary>
public static class PlaybackEndpoints
{
    public static RouteGroupBuilder MapPlaybackEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapPost("/playback/decide", DecideAsync)
            .WithTags("Playback")
            .WithName("decidePlayback")
            .WithSummary("Decide direct play, remux or transcode, start or change the session and return signed stream and subtitle URLs.")
            .WithDescription("With sessionId the session keeps its ID and token and gets a new decision (track or quality change, fresh URLs). "
                + "400 playback.profile_invalid, playback.stream_not_found. 404 item.not_found, playback.version_not_found. "
                + "409 playback.not_playable, playback.session_not_replaceable, playback.session_conflict. 429 playback.limit_reached, playback.transcode_space.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        api.MapGet("/playback/languages", () => TypedResults.Ok<IReadOnlyList<PlaybackLanguageView>>(
                [.. PlaybackLanguages.Known.Select(l => new PlaybackLanguageView(l.Code, l.Bcp47))]))
            .WithTags("Playback")
            .WithName("listPlaybackLanguages")
            .WithSummary("Languages for audio and subtitle preferences: stored code (ISO 639-2/B) and BCP 47 for display names.")
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized);
        return api;
    }

    private static async Task<Results<Ok<DecideResponse>, ProblemHttpResult>> DecideAsync(
        DecideRequest request, ClaimsPrincipal user, HttpContext context, DecideFlow flow, NetworkPolicy network, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId || SnugshelfClaims.DeviceId(user) is not { } deviceId)
            return ApiProblem.NotSignedIn();
        var isRemote = !network.IsLocal(context.Connection.RemoteIpAddress);
        var result = await flow.DecideAsync(userId, deviceId, SnugshelfClaims.IsAdmin(user), isRemote, request, cancellationToken);
        return result.Value is { } value ? TypedResults.Ok(value) : PlaybackProblems.From(result.Failure!);
    }
}

/// <summary>Abbildung eines <see cref="PlaybackFailure"/> auf eine Problem-Antwort.</summary>
public static class PlaybackProblems
{
    public static ProblemHttpResult From(PlaybackFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return ApiProblem.Create(failure.Status, failure.Code, failure.Message);
    }
}
