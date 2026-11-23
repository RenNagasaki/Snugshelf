using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Server.Http;
using Snugshelf.Server.Playback;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/files/{id}</c> (Direct Play mit Range) und <c>/subtitles/{streamId}.vtt</c> (WebVTT), Eigentümer <c>m3-direct</c>
/// (D81, B-6). Ohne Header, nur mit <c>st</c> über <see cref="MediaSessionFilter"/>. Welle 0 prüft, dass Datei bzw. Spur zur
/// Version der Session gehören (403), und antwortet sonst 501. Grabstein während der Wiedergabe → 404, der Client fragt
/// <c>GET /sessions/{id}</c> (N-4).
/// </summary>
public static class MediaFileEndpoints
{
    public static RouteGroupBuilder MapMediaFileEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        var media = api.MapGroup("").WithTags("Media").AllowAnonymous().RequireRateLimiting(RateLimitPolicies.Media)
            .AddEndpointFilter<MediaSessionFilter>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
        media.MapGet("/files/{id:guid}", FileAsync)
            .WithName("getMediaFile")
            .WithSummary("A media file of the session's version for direct play, with range requests. Needs st from decide, no header.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached.");
        media.MapGet("/subtitles/{id:guid}.vtt", SubtitleAsync)
            .WithName("getSubtitle")
            .WithSummary("A text subtitle track of the session's version as WebVTT. Needs st from decide, no header.")
            .WithDescription("401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached.");
        return api;
    }

    private static async Task<IResult> FileAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.Id == id).Select(f => new { f.MediaVersionId, f.MissingSince })
            .SingleOrDefaultAsync(cancellationToken);
        if (file is null || file.MissingSince is not null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "File not found.");
        if (file.MediaVersionId != session.MediaVersionId)
            return MediaSessionFilter.NotInSession();
        // Auslieferung mit Range: m3-direct.
        return ApiProblem.NotImplemented();
    }

    private static async Task<IResult> SubtitleAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var stream = await db.MediaStreams.AsNoTracking().Where(s => s.Id == id && s.Type == MediaStreamType.Subtitle)
            .Select(s => new { db.MediaFiles.Single(f => f.Id == s.MediaFileId).MediaVersionId })
            .SingleOrDefaultAsync(cancellationToken);
        if (stream is null)
            return ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Subtitle not found.");
        if (stream.MediaVersionId != session.MediaVersionId)
            return MediaSessionFilter.NotInSession();
        // Umwandlung nach WebVTT: m3-direct.
        return ApiProblem.NotImplemented();
    }
}
