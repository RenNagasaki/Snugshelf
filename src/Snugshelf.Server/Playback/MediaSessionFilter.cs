using System.Collections.Concurrent;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Metadata.Images;
using Snugshelf.Server.Http;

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
/// </summary>
public sealed partial class MediaSessionFilter(
    IMediaUrlSigner signer,
    ISessionRegistry sessions,
    TimeProvider time,
    ILogger<MediaSessionFilter> logger) : IEndpointFilter
{
    public const string ItemKey = "snugshelf.media-session";

    /// <summary>Höchstens ein Log je Session in diesem Abstand.</summary>
    public static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastLog = new();

    public static MediaSessionContext? Session(HttpContext context) =>
        context?.Items.TryGetValue(ItemKey, out var value) == true ? value as MediaSessionContext : null;

    public static IResult NotInSession() =>
        ApiProblem.Create(StatusCodes.Status403Forbidden, PlaybackErrors.NotInSession, "This file or track is not part of the session.");

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var routeToken = http.Request.RouteValues.TryGetValue("st", out var value) ? value as string : null;
        var token = routeToken ?? http.Request.Query["st"].ToString();
        Guid? pathSession = http.Request.RouteValues.TryGetValue("sessionId", out var raw) && Guid.TryParse(raw as string, out var parsed) ? parsed : null;

        var result = await signer.VerifySessionAsync(token, pathSession, http.RequestAborted).ConfigureAwait(false);
        if (result.Status != MediaTokenStatus.Valid)
        {
            LogRejected(result);
            return result.Status switch
            {
                MediaTokenStatus.SessionEnded => ApiProblem.Create(StatusCodes.Status401Unauthorized, PlaybackErrors.SessionEnded,
                    "The playback session has ended. Ask GET /sessions/{id} for the reason."),
                MediaTokenStatus.SessionBlocked => ApiProblem.Create(StatusCodes.Status429TooManyRequests, PlaybackErrors.LimitReached,
                    "The playback limit is reached."),
                _ => ApiProblem.Create(StatusCodes.Status401Unauthorized, ImageService.TokenInvalidCode, "The media token is not valid."),
            };
        }

        if (sessions.Find(result.SessionId) is not { } session)
        {
            LogRejected(result);
            return ApiProblem.Create(StatusCodes.Status401Unauthorized, PlaybackErrors.SessionEnded,
                "The playback session has ended. Ask GET /sessions/{id} for the reason.");
        }
        http.Items[ItemKey] = new MediaSessionContext(session.SessionId, session.UserId, session.MediaVersionId, session.Decision);
        sessions.Touch(session.SessionId);
        return await next(context).ConfigureAwait(false);
    }

    private void LogRejected(SessionTokenResult result)
    {
        var now = time.GetUtcNow();
        var key = result.SessionId;
        if (_lastLog.TryGetValue(key, out var last) && now - last < LogInterval)
            return;
        _lastLog[key] = now;
        if (_lastLog.Count > 10_000)
        {
            foreach (var (id, at) in _lastLog.Where(e => now - e.Value >= LogInterval).ToList())
                _lastLog.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(id, at));
        }
        LogMediaRejected(logger, result.SessionId, result.Status, result.EndReason);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Media request rejected for session {SessionId}: {Status} ({EndReason})")]
    private static partial void LogMediaRejected(ILogger logger, Guid sessionId, MediaTokenStatus status, SessionEndReason? endReason);
}
