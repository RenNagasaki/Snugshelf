using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/live/{channelId}/{lt}/...</c> (LIVE_TV "Stream URL forms"): the shared live HLS stream per channel and profile and
/// the per-viewer timeshift stream, <c>m6-livehls</c>; until then 501. Anonymous like <c>/stream</c>: the viewer token
/// <c>lt</c> is a path segment so that relative URIs in playlists work.
/// </summary>
public static class LiveStreamEndpoints
{
    private const string Playlist = "application/vnd.apple.mpegurl";
    private const string Media = "video/mp4";

    public static RouteGroupBuilder MapLiveStreamEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var live = api.MapGroup("/live/{channelId:guid}/{lt}").WithTags(ChannelEndpoints.Tag)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        live.MapGet("/{profile}/live.m3u8", LivePlaylist)
            .WithName("getLivePlaylist")
            .WithSummary("Sliding-window live playlist of a channel and profile, EXT-X-PROGRAM-DATE-TIME on every segment.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found.")
            .Produces<string>(StatusCodes.Status200OK, Playlist);
        live.MapGet("/{profile}/{initHash}/init.mp4", LiveInit)
            .WithName("getLiveInit")
            .WithSummary("Init segment of a channel and profile; initHash changes with the stream parameters.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found.")
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/{profile}/seg/{mediaSequence:long}.m4s", LiveSegment)
            .WithName("getLiveSegment")
            .WithSummary("Media segment by media sequence number, counted from the channel epoch.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found (outside the kept window).")
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/shift/{rev}/live.m3u8", ShiftPlaylist)
            .WithName("getTimeshiftPlaylist")
            .WithSummary("Live playlist of the viewer's timeshift stream after a long pause; rev is the revision of its decision.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found (also an outdated revision).")
            .Produces<string>(StatusCodes.Status200OK, Playlist);
        live.MapGet("/shift/{rev}/{initHash}/init.mp4", ShiftInit)
            .WithName("getTimeshiftInit")
            .WithSummary("Init segment of the viewer's timeshift stream.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found.")
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/shift/{rev}/seg/{n:long}.m4s", ShiftSegment)
            .WithName("getTimeshiftSegment")
            .WithSummary("Media segment of the viewer's timeshift stream.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 404 request.not_found.")
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        return api;
    }

    private static ProblemHttpResult LivePlaylist(Guid channelId, string lt, string profile) => ApiProblem.NotImplemented();

    private static ProblemHttpResult LiveInit(Guid channelId, string lt, string profile, string initHash) => ApiProblem.NotImplemented();

    private static ProblemHttpResult LiveSegment(Guid channelId, string lt, string profile, long mediaSequence) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ShiftPlaylist(Guid channelId, string lt, string rev) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ShiftInit(Guid channelId, string lt, string rev, string initHash) => ApiProblem.NotImplemented();

    private static ProblemHttpResult ShiftSegment(Guid channelId, string lt, string rev, long n) => ApiProblem.NotImplemented();
}
