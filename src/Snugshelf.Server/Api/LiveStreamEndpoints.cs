using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;
using Snugshelf.Server.Playback;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Server.Api;

/// <summary>
/// Live HLS routes (LIVE_TV "Stream URL forms" and "Wave 0e additions", plan <c>m6-livehls</c>).
/// <list type="bullet">
/// <item><c>/live/{channelId}/{lt}/...</c>: the shared stream per channel and profile and the viewer's timeshift stream.
/// Anonymous like <c>/stream</c>: the viewer token <c>lt</c> is a path segment so that relative URIs in playlists work,
/// checked by <see cref="MediaSessionFilter"/>. Every request checks the channel for the viewer's user through
/// <see cref="LiveChannelAccess"/> (404 <c>channel.not_found</c> within one segment after losing access) and the profile
/// (the viewer's run profile, else 404), then asks <see cref="ILiveStreams"/>; without one registered the routes answer 501.
/// A playlist request of a viewer on the shared stream whose run does not exist joins it again. A segment answered 200
/// advances the viewer at a program boundary (<see cref="LiveViewerAdvance"/>).</item>
/// <item><c>/live/{channelId}/viewers/{viewerId}</c>: signed in, only the viewer's own user (else 404
/// <c>playback.session_not_found</c>): progress, timeshift start and stop, leave.</item>
/// </list>
/// </summary>
public static class LiveStreamEndpoints
{
    private const string Playlist = "application/vnd.apple.mpegurl";
    private const string Media = "video/mp4";
    private const string ViewerRoute = "/live/{channelId:guid}/viewers/{viewerId:guid}";
    private const string StreamErrors = "401 media.token_invalid, playback.session_ended. 404 channel.not_found (the viewer lost access), "
        + "request.not_found (outside the window, unknown init hash or revision, other profile). 429 playback.limit_reached. "
        + "503 server.unavailable (not ready in time, or the channel run failed).";

    public static RouteGroupBuilder MapLiveStreamEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var live = api.MapGroup("/live/{channelId:guid}/{lt}").WithTags(ChannelEndpoints.Tag)
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .AddEndpointFilter<MediaSessionFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        live.MapGet("/{profile}/live.m3u8", LivePlaylistAsync)
            .WithName("getLivePlaylist")
            .WithSummary("Sliding-window live playlist of a channel and profile, EXT-X-PROGRAM-DATE-TIME on every segment.")
            .WithDescription(StreamErrors + " 429 livetv.capacity (the run had to start again and cannot).")
            .Produces<string>(StatusCodes.Status200OK, Playlist);
        live.MapGet("/{profile}/{initHash}/init.mp4", LiveInitAsync)
            .WithName("getLiveInit")
            .WithSummary("Init segment of a channel and profile; initHash is the content hash of the init file.")
            .WithDescription(StreamErrors)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/{profile}/seg/{mediaSequence:long}.m4s", LiveSegmentAsync)
            .WithName("getLiveSegment")
            .WithSummary("Media segment by media sequence number, counted from the channel epoch.")
            .WithDescription(StreamErrors)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/shift/{rev}/live.m3u8", ShiftPlaylistAsync)
            .WithName("getTimeshiftPlaylist")
            .WithSummary("Live playlist of the viewer's timeshift stream after a long pause; rev identifies one timeshift stream of the viewer.")
            .WithDescription(StreamErrors)
            .Produces<string>(StatusCodes.Status200OK, Playlist);
        live.MapGet("/shift/{rev}/{initHash}/init.mp4", ShiftInitAsync)
            .WithName("getTimeshiftInit")
            .WithSummary("Init segment of the viewer's timeshift stream.")
            .WithDescription(StreamErrors)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);
        live.MapGet("/shift/{rev}/seg/{n:long}.m4s", ShiftSegmentAsync)
            .WithName("getTimeshiftSegment")
            .WithSummary("Media segment of the viewer's timeshift stream.")
            .WithDescription(StreamErrors)
            .Produces(StatusCodes.Status200OK, responseType: null, contentType: Media);

        var viewers = api.MapGroup(ViewerRoute).WithTags(ChannelEndpoints.Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
        viewers.MapPost("/progress", ReportProgressAsync)
            .WithName("reportLiveProgress")
            .WithSummary("Report the program date-time on screen every 10 s and on pause, resume, back to live and stop. Answers the state of the viewer's session.")
            .WithDescription("At the current content program the session and the item's progress are written, at the last content program "
                + "only the item's progress, at a filler nothing. An ended viewer answers state ended with its reason. "
                + "404 playback.session_not_found (another user's, unknown or other-channel viewer).");
        viewers.MapPost("/timeshift", StartTimeshiftAsync)
            .WithName("startLiveTimeshift")
            .WithSummary("Start the viewer's timeshift stream at a program date-time after a pause beyond the window.")
            .WithDescription("at must lie at or before now and at or after the start of the viewer's last content program. "
                + "404 request.not_found (at outside that range), playback.session_not_found. 429 playback.limit_reached. "
                + "501 request.not_implemented (no channel runs).")
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        viewers.MapDelete("/timeshift", StopTimeshiftAsync)
            .WithName("stopLiveTimeshift")
            .WithSummary("Back to live: end the viewer's timeshift stream and join the shared stream again.")
            .WithDescription("404 playback.session_not_found. 429 livetv.capacity (the run cannot start; the timeshift stream stays). "
                + "501 request.not_implemented (no channel runs).")
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
        // On the parent group: a "" pattern inside the viewer group would leave a trailing slash in the route and OpenAPI path.
        api.MapDelete(ViewerRoute, LeaveAsync)
            .WithTags(ChannelEndpoints.Tag)
            .RequireAuthorization()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithName("leaveLiveChannel")
            .WithSummary("Leave the channel: ends the viewer's session (Stopped) and leaves the channel run.")
            .WithDescription("404 playback.session_not_found.");
        return api;
    }

    private static async Task<IResult> LivePlaylistAsync(Guid channelId, string lt, string profile, HttpContext context, LiveChannelAccess access,
        CancellationToken cancellationToken)
    {
        if (await CheckAsync(context, channelId, profile, access, cancellationToken) is { } refused)
            return refused;
        var streams = Streams(context)!;
        var viewer = MediaSessionFilter.Viewer(context)!;
        var onSharedStream = MediaSessionFilter.Session(context)!.Decision.Mode == PlaybackMode.Live;
        if (onSharedStream && streams.RunState(channelId, profile) == LiveRunState.None)
        {
            if (context.RequestServices.GetService<IEnumerable<IChannelRuns>>()?.LastOrDefault() is not { } runs)
                return ApiProblem.NotImplemented();
            var joined = await runs.JoinAsync(channelId, profile, viewer.ViewerId, cancellationToken);
            if (!joined.Succeeded)
                return ChannelEndpoints.Problem(joined);
        }
        return PlaylistResult(context, await streams.PlaylistAsync(Key(context, channelId, profile, null), cancellationToken));
    }

    private static async Task<IResult> LiveInitAsync(Guid channelId, string lt, string profile, string initHash, HttpContext context,
        LiveChannelAccess access, CancellationToken cancellationToken) =>
        await CheckAsync(context, channelId, profile, access, cancellationToken) is { } refused
            ? refused
            : await InitResultAsync(context, await Streams(context)!.InitAsync(Key(context, channelId, profile, null), initHash, cancellationToken));

    private static async Task<IResult> LiveSegmentAsync(Guid channelId, string lt, string profile, long mediaSequence, HttpContext context,
        LiveChannelAccess access, LiveViewerAdvance advance, SnugshelfSettings settings, CancellationToken cancellationToken) =>
        await CheckAsync(context, channelId, profile, access, cancellationToken) is { } refused
            ? refused
            : await SegmentResultAsync(context, await Streams(context)!.SegmentAsync(Key(context, channelId, profile, null), mediaSequence, cancellationToken),
                advance, settings, cancellationToken);

    private static async Task<IResult> ShiftPlaylistAsync(Guid channelId, string lt, string rev, HttpContext context, LiveChannelAccess access,
        CancellationToken cancellationToken) =>
        await CheckAsync(context, channelId, null, access, cancellationToken) is { } refused
            ? refused
            : PlaylistResult(context, await Streams(context)!.PlaylistAsync(Key(context, channelId, null, rev), cancellationToken));

    private static async Task<IResult> ShiftInitAsync(Guid channelId, string lt, string rev, string initHash, HttpContext context,
        LiveChannelAccess access, CancellationToken cancellationToken) =>
        await CheckAsync(context, channelId, null, access, cancellationToken) is { } refused
            ? refused
            : await InitResultAsync(context, await Streams(context)!.InitAsync(Key(context, channelId, null, rev), initHash, cancellationToken));

    private static async Task<IResult> ShiftSegmentAsync(Guid channelId, string lt, string rev, long n, HttpContext context,
        LiveChannelAccess access, LiveViewerAdvance advance, SnugshelfSettings settings, CancellationToken cancellationToken) =>
        await CheckAsync(context, channelId, null, access, cancellationToken) is { } refused
            ? refused
            : await SegmentResultAsync(context, await Streams(context)!.SegmentAsync(Key(context, channelId, null, rev), n, cancellationToken),
                advance, settings, cancellationToken);

    private static async Task<Results<Ok<SessionView>, ProblemHttpResult>> ReportProgressAsync(Guid channelId, Guid viewerId,
        LiveProgressRequest request, ClaimsPrincipal user, LiveViewerProgress progress, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await progress.ReportAsync(userId, channelId, viewerId, request.At, request.Paused, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : PlaybackProblems.From(result.Failure!);
    }

    private static async Task<Results<Ok<LiveTimeshiftView>, ProblemHttpResult>> StartTimeshiftAsync(Guid channelId, Guid viewerId,
        LiveTimeshiftRequest request, ClaimsPrincipal user, LiveViewerActions actions, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await actions.StartTimeshiftAsync(userId, channelId, viewerId, request.At, cancellationToken);
        return result.Value is { } view ? TypedResults.Ok(view) : ChannelEndpoints.Problem(result);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> StopTimeshiftAsync(Guid channelId, Guid viewerId, ClaimsPrincipal user,
        LiveViewerActions actions, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await actions.StopTimeshiftAsync(userId, channelId, viewerId, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : ChannelEndpoints.Problem(result);
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> LeaveAsync(Guid channelId, Guid viewerId, ClaimsPrincipal user,
        LiveViewerActions actions, CancellationToken cancellationToken)
    {
        if (SnugshelfClaims.UserId(user) is not { } userId)
            return ApiProblem.NotSignedIn();
        var result = await actions.LeaveAsync(userId, channelId, viewerId, cancellationToken);
        return result.Succeeded ? TypedResults.NoContent() : ChannelEndpoints.Problem(result);
    }

    /// <summary>501 without a runtime, then the channel access of the viewer's user and, on the shared stream, its run profile.</summary>
    private static async Task<IResult?> CheckAsync(HttpContext context, Guid channelId, string? profile, LiveChannelAccess access,
        CancellationToken cancellationToken)
    {
        if (Streams(context) is null)
            return ApiProblem.NotImplemented();
        var viewer = MediaSessionFilter.Viewer(context)!;
        var allowed = await access.CheckAsync(viewer.UserId, viewer.ViewerId, channelId, bypassCache: false, cancellationToken);
        if (!allowed.Succeeded)
            return ChannelEndpoints.Problem(allowed);
        if (profile is not null && !string.Equals(profile, viewer.Profile, StringComparison.Ordinal))
            return ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "This is not the viewer's profile.",
                text: ProblemText.Of("problems.request.not_found.livetv_viewer_profile"));
        return null;
    }

    private static ILiveStreams? Streams(HttpContext context) => context.RequestServices.GetService<IEnumerable<ILiveStreams>>()?.LastOrDefault();

    private static LiveStreamKey Key(HttpContext context, Guid channelId, string? profile, string? rev) =>
        new(channelId, MediaSessionFilter.Viewer(context)!.ViewerId, profile, rev);

    private static IResult PlaylistResult(HttpContext context, LiveStreamAnswer answer)
    {
        if (answer.Status != StatusCodes.Status200OK || answer.Playlist is null)
            return Problem(context, answer);
        context.Response.Headers.CacheControl = "no-store";
        return Results.Text(answer.Playlist, Playlist);
    }

    private static async Task<IResult> InitResultAsync(HttpContext context, LiveStreamAnswer answer)
    {
        if (answer.Status != StatusCodes.Status200OK || answer.Files is null)
            return Problem(context, answer);
        return await StreamEndpoints.FilesResult.OpenAsync(answer.Files, "private, max-age=31536000, immutable") as IResult ?? NotFound();
    }

    private static async Task<IResult> SegmentResultAsync(HttpContext context, LiveStreamAnswer answer, LiveViewerAdvance advance,
        SnugshelfSettings settings, CancellationToken cancellationToken)
    {
        if (answer.Status != StatusCodes.Status200OK || answer.Files is null)
            return Problem(context, answer);
        if (answer.FirstFragmentAt is { } firstFragmentAt)
            await advance.AfterSegmentAsync(MediaSessionFilter.Viewer(context)!.ViewerId, firstFragmentAt, cancellationToken);
        var live = settings.LiveTv;
        var maxAge = (live.WindowSegments + live.KeepSegments) * live.SegmentSeconds;
        return await StreamEndpoints.FilesResult.OpenAsync(answer.Files, string.Create(CultureInfo.InvariantCulture, $"private, max-age={maxAge}")) as IResult ?? NotFound();
    }

    private static ProblemHttpResult Problem(HttpContext context, LiveStreamAnswer answer)
    {
        var status = answer.Status == StatusCodes.Status200OK ? StatusCodes.Status404NotFound : answer.Status;
        if (status == StatusCodes.Status503ServiceUnavailable)
            ApiProblem.SetRetryAfter(context.Response, TimeSpan.FromSeconds(2));
        var code = answer.Code ?? ProblemCodes.ForStatus(status);
        var title = status switch
        {
            StatusCodes.Status404NotFound => "Not found.",
            StatusCodes.Status503ServiceUnavailable => "The live stream is not available.",
            _ => "The live stream request was refused.",
        };
        return code switch
        {
            LiveStreamCodes.NotFound => ApiProblem.Create(status, code, title, text: ProblemText.Of("problems.request.not_found.livetv_stream")),
            LiveStreamCodes.Unavailable => ApiProblem.Create(status, code, title, text: ProblemText.Of("problems.server.unavailable.livetv_stream")),
            _ => ApiProblem.Create(status, code, title),
        };
    }

    private static ProblemHttpResult NotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Segment not found.", text: ProblemText.Of("problems.request.not_found.livetv_stream"));
}
