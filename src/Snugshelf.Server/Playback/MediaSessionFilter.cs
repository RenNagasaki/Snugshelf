using System.Collections.Concurrent;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Metadata.Images;
using Snugshelf.Server.Http;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Server.Playback;

/// <summary>Eine geprüfte Session eines Medien-Requests, im <see cref="HttpContext"/> unter <see cref="MediaSessionFilter.ItemKey"/>.</summary>
public sealed record MediaSessionContext(Guid SessionId, Guid UserId, Guid MediaVersionId, PlaybackDecision Decision);

/// <summary>
/// Gemeinsame Prüfkette aller Medien-Requests (D81, B-6) für <c>/files</c>, <c>/subtitles</c> (Token <c>st</c> als Query)
/// und <c>/stream/{sessionId}/{st}/…</c> (Pfad): HMAC und <see cref="ISessionLiveness"/> über
/// <see cref="IMediaUrlSigner.VerifySessionAsync"/>, dann <see cref="MediaSessionContext"/> in den Kontext und
/// <see cref="ISessionRegistry.Touch"/>. Abbildung: kaputt oder fremd → 401 <c>media.token_invalid</c>, beendet → 401
/// <c>playback.session_ended</c>, ruhend über dem Limit → 429 <c>playback.limit_reached</c>. Ob Datei oder Spur zur
/// Version der Session gehören (sonst 403 <c>playback.not_in_session</c>), prüft der Endpunkt über
/// <see cref="NotInSession"/>. Abgelehnte Requests prüfen nur im Speicher und loggen höchstens einmal je Minute und
/// Session (WebKit fragt im Kreis, Spike M3). Policy <c>media</c> und <c>Referrer-Policy: no-referrer</c> kommen von
/// Gruppe bzw. Pipeline.
/// <para>
/// Live HLS (route value <c>lt</c>, viewer token <c>l1</c>, LIVE_TV "Stream URL forms"): format and key (401
/// <c>media.token_invalid</c>), the viewer through <see cref="LiveSessions"/> (unknown or ended: 401
/// <c>playback.session_ended</c>, the MAC needs the user of the viewer's session), the MAC for that user and the route
/// channel equal to the viewer's (else 401 <c>media.token_invalid</c>), liveness of the open session as for <c>s1</c>,
/// then <see cref="MediaSessionContext"/>, <see cref="LiveViewer"/> under <see cref="ViewerKey"/>, the register's
/// <c>Touch</c> and <see cref="ILiveStreams.Touch"/>.
/// </para>
/// </summary>
public sealed partial class MediaSessionFilter(
    IMediaUrlSigner signer,
    ISigningKeys keys,
    ISessionRegistry sessions,
    LiveSessions viewers,
    IEnumerable<ILiveStreams> liveStreams,
    TimeProvider time,
    ILogger<MediaSessionFilter> logger) : IEndpointFilter
{
    public const string ItemKey = "snugshelf.media-session";

    public const string ViewerKey = "snugshelf.live-viewer";

    private readonly ILiveStreams? _liveStreams = liveStreams.LastOrDefault();

    /// <summary>Höchstens ein Log je Session in diesem Abstand.</summary>
    public static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastLog = new();

    public static MediaSessionContext? Session(HttpContext context) =>
        context?.Items.TryGetValue(ItemKey, out var value) == true ? value as MediaSessionContext : null;

    public static LiveViewer? Viewer(HttpContext context) =>
        context?.Items.TryGetValue(ViewerKey, out var value) == true ? value as LiveViewer : null;

    public static IResult NotInSession() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, PlaybackErrors.NotInSession, "This file or track is not part of the session.");

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        if (http.Request.RouteValues.TryGetValue("lt", out var viewerToken))
            return await ViewerAsync(context, next, viewerToken as string).ConfigureAwait(false);
        var routeToken = http.Request.RouteValues.TryGetValue("st", out var value) ? value as string : null;
        var token = routeToken ?? http.Request.Query["st"].ToString();
        Guid? pathSession = http.Request.RouteValues.TryGetValue("sessionId", out var raw) && Guid.TryParse(raw as string, out var parsed) ? parsed : null;

        var result = await signer.VerifySessionAsync(token, pathSession, http.RequestAborted).ConfigureAwait(false);
        if (result.Status != MediaTokenStatus.Valid)
        {
            LogRejected(result);
            return result.Status switch
            {
                MediaTokenStatus.SessionEnded => SessionEnded(http),
                MediaTokenStatus.SessionBlocked => LimitReached(http),
                _ => TokenInvalid(http),
            };
        }

        if (sessions.Find(result.SessionId) is not { } session)
        {
            LogRejected(result);
            return SessionEnded(http);
        }
        http.Items[ItemKey] = new MediaSessionContext(session.SessionId, session.UserId, session.MediaVersionId, session.Decision);
        sessions.Touch(session.SessionId);
        return await next(context).ConfigureAwait(false);
    }

    private async ValueTask<object?> ViewerAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next, string? token)
    {
        var http = context.HttpContext;
        var cancellationToken = http.RequestAborted;
        if (signer.ReadViewerToken(token) is not { } info || keys.Find(SigningKeyPurpose.MediaUrl, info.Kid) is null)
            return TokenInvalid(http);
        if (await viewers.FindAsync(info.ViewerId, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return RejectViewer(info.ViewerId, MediaTokenStatus.SessionUnknown, SessionEnded(http));
        var channelMatches = http.Request.RouteValues.TryGetValue("channelId", out var raw) && Guid.TryParse(raw as string, out var channelId)
            && channelId == viewer.ChannelId;
        if (signer.VerifyViewer(token, viewer.UserId) != MediaTokenStatus.Valid || !channelMatches)
            return RejectViewer(info.ViewerId, MediaTokenStatus.Invalid, TokenInvalid(http));
        if (viewer.SessionId is not { } sessionId)
            return RejectViewer(info.ViewerId, MediaTokenStatus.SessionEnded, SessionEnded(http));

        var liveness = await sessions.CheckAsync(sessionId, cancellationToken).ConfigureAwait(false);
        if (liveness.State == SessionLivenessState.Blocked)
            return RejectViewer(info.ViewerId, MediaTokenStatus.SessionBlocked, LimitReached(http));
        if (liveness.State != SessionLivenessState.Alive || sessions.Find(sessionId) is not { } session)
            return RejectViewer(info.ViewerId, MediaTokenStatus.SessionEnded, SessionEnded(http));
        http.Items[ItemKey] = new MediaSessionContext(session.SessionId, session.UserId, session.MediaVersionId, session.Decision);
        http.Items[ViewerKey] = viewer;
        sessions.Touch(session.SessionId);
        _liveStreams?.Touch(viewer.ViewerId);
        return await next(context).ConfigureAwait(false);
    }

    private IResult RejectViewer(Guid viewerId, MediaTokenStatus status, IResult answer)
    {
        if (ShouldLog(viewerId))
            LogViewerRejected(logger, viewerId, status);
        return answer;
    }

    private static IResult TokenInvalid(HttpContext http) => HeaderOnly(http,
        ApiProblem.Create(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "The media token is not valid."));

    private static IResult SessionEnded(HttpContext http) => HeaderOnly(http,
        ApiProblem.Create(StatusCodes.Status401Unauthorized, PlaybackErrors.SessionEnded,
            "The playback session has ended. Ask GET /sessions/{id} for the reason."));

    private static IResult LimitReached(HttpContext http) => HeaderOnly(http,
        ApiProblem.Create(StatusCodes.Status429TooManyRequests, PlaybackErrors.LimitReached, "The playback limit is reached."));

    // Refused media requests come in loops (WebKit, HLS) and are checked in memory only: their text reads no user from the database.
    private static IResult HeaderOnly(HttpContext http, IResult problem)
    {
        ProblemLanguage.UseHeaderOnly(http);
        return problem;
    }

    private void LogRejected(SessionTokenResult result)
    {
        if (ShouldLog(result.SessionId))
            LogMediaRejected(logger, result.SessionId, result.Status, result.EndReason);
    }

    private bool ShouldLog(Guid key)
    {
        var now = time.GetUtcNow();
        if (_lastLog.TryGetValue(key, out var last) && now - last < LogInterval)
            return false;
        _lastLog[key] = now;
        if (_lastLog.Count > 10_000)
        {
            foreach (var (id, at) in _lastLog.Where(e => now - e.Value >= LogInterval).ToList())
                _lastLog.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(id, at));
        }
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Media request rejected for session {SessionId}: {Status} ({EndReason})")]
    private static partial void LogMediaRejected(ILogger logger, Guid sessionId, MediaTokenStatus status, SessionEndReason? endReason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live stream request rejected for viewer {ViewerId}: {Status}")]
    private static partial void LogViewerRejected(ILogger logger, Guid viewerId, MediaTokenStatus status);
}
