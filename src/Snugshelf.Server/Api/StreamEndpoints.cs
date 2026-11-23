using Snugshelf.Server.Http;
using Snugshelf.Server.Playback;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/stream/{sessionId}/{st}/…</c>: HLS-fMP4 für Remux und Transcode (Playlists, Init-Segment, Segmente), Eigentümer
/// <c>m3-transcode</c> (D81, B-6). Das Token steht als Pfadsegment, damit relative URIs in Playlists funktionieren.
/// Prüfung über <see cref="MediaSessionFilter"/>, Welle 0 danach 501.
/// </summary>
public static class StreamEndpoints
{
    public static RouteGroupBuilder MapStreamEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/stream/{sessionId:guid}/{st}/{**path}", Stream)
            .WithTags("Media")
            .WithName("getStream")
            .WithSummary("HLS playlist or segment of a remux or transcode session. The token is a path segment, no header.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 429 playback.limit_reached, playback.transcode_space.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .AddEndpointFilter<MediaSessionFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        return api;
    }

    private static IResult Stream(Guid sessionId, string st, string? path) => ApiProblem.NotImplemented();
}
