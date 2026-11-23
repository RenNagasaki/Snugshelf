using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Playback;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/files/{id}</c> (Direct Play mit Range) und <c>/subtitles/{streamId}.vtt</c> (WebVTT), Eigentümer <c>m3-direct</c>
/// (D81, B-6). Ohne Header, nur mit <c>st</c> über <see cref="MediaSessionFilter"/>. Datei bzw. Spur müssen zur Version der
/// Session gehören (403). Pfade kommen nur aus der DB und müssen unter einem Ordner der Bibliothek der Datei liegen, sonst
/// 404 (auch ein <c>ExternalPath</c>). Grabstein während der Wiedergabe → 404, der Client fragt <c>GET /sessions/{id}</c> (N-4).
/// <c>/files</c> liefert über <c>PhysicalFile</c> mit Range-Verarbeitung (206, 416, <c>If-Range</c>, <c>ETag</c> aus Größe und
/// mtime der Datei auf der Platte), ohne zu puffern.
/// </summary>
public static class MediaFileEndpoints
{
    public const string VttContentType = "text/vtt; charset=utf-8";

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
            .WithDescription("200 or 206 with the bytes (Content-Type from the container, ETag from size and mtime, If-Range). 416 for a range outside the file. "
                + "401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached.")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream")
            .Produces(StatusCodes.Status206PartialContent, contentType: "application/octet-stream")
            .Produces(StatusCodes.Status416RangeNotSatisfiable);
        media.MapGet("/subtitles/{id:guid}.vtt", SubtitleAsync)
            .WithName("getSubtitle")
            .WithSummary("A text subtitle track of the session's version as WebVTT. Needs st from decide, no header.")
            .WithDescription("Image subtitles (PGS, VobSub) are burned in and answer 404 here. "
                + "401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached. "
                + "500 server.internal_error when the conversion fails.")
            .Produces(StatusCodes.Status200OK, contentType: "text/vtt")
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        return api;
    }

    private static async Task<IResult> FileAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var file = await db.MediaFiles.AsNoTracking().Where(f => f.Id == id)
            .Select(f => new { f.MediaVersionId, f.MissingSince, f.Path, f.LibraryFolderId })
            .SingleOrDefaultAsync(cancellationToken);
        if (file is null || file.MissingSince is not null)
            return FileNotFound();
        if (file.MediaVersionId != session.MediaVersionId)
            return MediaSessionFilter.NotInSession();
        if (await InLibraryAsync(db, file.LibraryFolderId, file.Path, cancellationToken) is not { } path)
            return FileNotFound();
        var info = new FileInfo(path);
        if (!info.Exists)
            return FileNotFound();
        var etag = new EntityTagHeaderValue($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}\"");
        return TypedResults.PhysicalFile(path, ContentType(path), lastModified: info.LastWriteTimeUtc, entityTag: etag, enableRangeProcessing: true);
    }

    private static async Task<IResult> SubtitleAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var stream = await db.MediaStreams.AsNoTracking().Where(s => s.Id == id && s.Type == MediaStreamType.Subtitle)
            .Join(db.MediaFiles, s => s.MediaFileId, f => f.Id,
                (s, f) => new { Stream = s, s.Codec, s.ExternalPath, f.MediaVersionId, f.Path, f.MissingSince, f.LibraryFolderId })
            .SingleOrDefaultAsync(cancellationToken);
        if (stream is null || stream.MissingSince is not null)
            return SubtitleNotFound();
        if (stream.MediaVersionId != session.MediaVersionId)
            return MediaSessionFilter.NotInSession();
        var format = MediaCodecNames.FromProbe(MediaStreamType.Subtitle, stream.Codec);
        if (format is null || SubtitleFormats.IsImage(format))
            return SubtitleNotFound();
        var external = !string.IsNullOrEmpty(stream.ExternalPath);
        if (await InLibraryAsync(db, stream.LibraryFolderId, external ? stream.ExternalPath! : stream.Path, cancellationToken) is not { } path)
            return SubtitleNotFound();

        var result = await db.MediaFiles.CountAsync(f => f.MediaVersionId == stream.MediaVersionId, cancellationToken) > 1
            ? await PartsAsync(db, id, stream.MediaVersionId, partSubtitles, cancellationToken)
            : await subtitles.GetAsync(SubtitleSource.Of(stream.Stream, path, await VideoOfAsync(db, stream.Stream.MediaFileId, cancellationToken)), cancellationToken);
        if (result.Path is null)
        {
            return result.Error == "source missing"
                ? SubtitleNotFound()
                : ApiProblem.Create(StatusCodes.Status500InternalServerError, ProblemCodes.InternalError, "The subtitle could not be converted.");
        }
        return TypedResults.PhysicalFile(result.Path, VttContentType);
    }

    /// <summary>Erste Videospur der Datei (Bildrate für MicroDVD, D89), sonst <c>null</c>.</summary>
    private static Task<MediaStream?> VideoOfAsync(SnugshelfDbContext db, Guid fileId, CancellationToken cancellationToken) =>
        db.MediaStreams.AsNoTracking().Where(s => s.MediaFileId == fileId && s.Type == MediaStreamType.Video && s.ExternalPath == null)
            .OrderBy(s => s.Index).FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Mehrteilige Version (D88): dieselbe Spur über alle Teile, jeder Pfad wie bei einer Datei gegen die Ordner der
    /// Bibliothek geprüft. Ein Teil außerhalb gilt wie eine fehlende Quelle (404).
    /// </summary>
    private static async Task<SubtitleFile> PartsAsync(SnugshelfDbContext db, Guid streamId, Guid versionId, IPartSubtitles partSubtitles,
        CancellationToken cancellationToken)
    {
        var version = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .SingleAsync(v => v.Id == versionId, cancellationToken);
        var stream = version.Files.SelectMany(f => f.Streams).Single(s => s.Id == streamId);
        var parts = new List<SubtitlePart>();
        foreach (var (part, file) in PartSubtitles.PartsOf(version, stream).Zip(MediaParts.Ordered(version)))
        {
            if (await InLibraryAsync(db, file.LibraryFolderId, part.MediaPath, cancellationToken) is not { } media)
                return SubtitleFile.Fail("source missing");
            SubtitleSource? source = null;
            if (part.Source is { } raw)
            {
                if (await InLibraryAsync(db, file.LibraryFolderId, raw.Path, cancellationToken) is not { } checkedPath)
                    return SubtitleFile.Fail("source missing");
                source = raw with { Path = checkedPath };
            }
            parts.Add(new SubtitlePart(media, source));
        }
        return await partSubtitles.GetAsync(streamId, parts, cancellationToken);
    }

    /// <summary>
    /// Normalisierter Pfad, wenn er unter einem Ordner der Bibliothek liegt, zu der <paramref name="folderId"/> gehört;
    /// sonst <c>null</c> (Ordner entfernt, Pfad außerhalb, <c>..</c>-Ausbruch).
    /// </summary>
    private static async Task<string?> InLibraryAsync(SnugshelfDbContext db, Guid? folderId, string raw, CancellationToken cancellationToken)
    {
        if (folderId is null || LibraryPaths.Normalize(raw) is not { } path)
            return null;
        var folders = await db.LibraryFolders.AsNoTracking()
            .Where(lf => lf.LibraryId == db.LibraryFolders.Where(x => x.Id == folderId).Select(x => x.LibraryId).FirstOrDefault())
            .Select(lf => lf.Path).ToListAsync(cancellationToken);
        return folders.Any(folder => LibraryPaths.Contains(folder, path)) ? path : null;
    }

    /// <summary><c>Content-Type</c> aus dem Container der Dateiendung.</summary>
    public static string ContentType(string path) => MediaCodecNames.Container(Path.GetExtension(path)) switch
    {
        MediaContainers.Mp4 => "video/mp4",
        MediaContainers.Mkv => "video/x-matroska",
        MediaContainers.Webm => "video/webm",
        MediaContainers.MpegTs => "video/mp2t",
        MediaContainers.Avi => "video/x-msvideo",
        _ => "application/octet-stream",
    };

    private static IResult FileNotFound() => ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "File not found.");

    private static IResult SubtitleNotFound() => ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Subtitle not found.");
}
