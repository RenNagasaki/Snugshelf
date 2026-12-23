using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Data;
using Snugshelf.Server.Http;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Playback;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/files/{id}</c> (Direct Play mit Range) und <c>/subtitles/{streamId}.vtt</c> (WebVTT), Eigentümer <c>m3-direct</c>
/// (D81, B-6). D134: <c>/subtitles/{streamId}.ass</c>, <c>/info</c> (typesetting flag, fonts) and <c>/fonts/{hash}</c>
/// with the same checks as <c>.vtt</c>. Ohne Header, nur mit <c>st</c> über <see cref="MediaSessionFilter"/>. Datei bzw. Spur müssen zur Version der
/// Session gehören (403). Pfade kommen nur aus der DB und müssen unter einem Ordner der Bibliothek der Datei liegen, sonst
/// 404 (auch ein <c>ExternalPath</c>). Grabstein während der Wiedergabe → 404, der Client fragt <c>GET /sessions/{id}</c> (N-4).
/// <c>/files</c> liefert über <c>PhysicalFile</c> mit Range-Verarbeitung (206, 416, <c>If-Range</c>, <c>ETag</c> aus Größe und
/// mtime der Datei auf der Platte), ohne zu puffern.
/// </summary>
public static partial class MediaFileEndpoints
{
    public const string VttContentType = "text/vtt; charset=utf-8";

    public const string AssContentType = "text/x-ssa; charset=utf-8";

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
        media.MapGet("/subtitles/{id:guid}.ass", AssAsync)
            .WithName("getSubtitleAss")
            .WithSummary("A text subtitle track of the session's version as ASS (styles, positions, typesetting). Needs st from decide, no header.")
            .WithDescription("An ASS/SSA source keeps its script, other text formats are converted. Image subtitles answer 404, "
                + "a multi-part version whose ASS parts differ in resolution, layout or styles answers 404 (use the WebVTT file). "
                + "401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached. "
                + "500 server.internal_error when the conversion fails.")
            .Produces(StatusCodes.Status200OK, contentType: "text/x-ssa")
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        media.MapGet("/subtitles/{id:guid}/info", InfoAsync)
            .WithName("getSubtitleInfo")
            .WithSummary("Whether a text subtitle track needs an ASS renderer (typeset) and the font attachments of its version. Needs st from decide, no header.")
            .WithDescription("typeset: ASS/SSA source or override tags beyond bold, italic, underline and strike-out; false when the dialogue "
                + "has letters outside Latin, Greek and Cyrillic and neither the version nor the script brings fonts. fonts only when typeset. "
                + "Same answers as the .ass file for image subtitles and incompatible parts (404). "
                + "401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached. "
                + "500 server.internal_error when the conversion fails.")
            .Produces<SubtitleInfo>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
        media.MapGet("/subtitles/{id:guid}/fonts/{hash}", FontAsync)
            .WithName("getSubtitleFont")
            .WithSummary("A font attachment of the subtitle track's version, by the URL from info. Needs st from decide, no header.")
            .WithDescription("Content-Type from the font format (font/ttf, font/otf, font/collection, font/woff, font/woff2), ETag = hash. "
                + "A hash that is not a font of the version answers 404. "
                + "401 media.token_invalid, playback.session_ended. 403 playback.not_in_session. 404 request.not_found. 429 playback.limit_reached.")
            .Produces(StatusCodes.Status200OK, null, "font/ttf", "font/otf", "font/collection", "font/woff", "font/woff2");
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

    private static Task<IResult> SubtitleAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, CancellationToken cancellationToken) =>
        ConvertedAsync(id, context, contexts, subtitles, partSubtitles, SubtitleOutput.WebVtt, VttContentType, cancellationToken);

    private static Task<IResult> AssAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, CancellationToken cancellationToken) =>
        ConvertedAsync(id, context, contexts, subtitles, partSubtitles, SubtitleOutput.Ass, AssContentType, cancellationToken);

    private static async Task<IResult> ConvertedAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, SubtitleOutput output, string contentType, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var (track, error) = await FindTrackAsync(id, context, db, cancellationToken);
        if (track is null)
            return error!;
        var result = await ConvertAsync(db, track, subtitles, partSubtitles, output, cancellationToken);
        return result.Path is null ? ConversionProblem(result) : TypedResults.PhysicalFile(result.Path, contentType);
    }

    private static async Task<IResult> InfoAsync(Guid id, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, IFontAttachments fonts, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var (track, error) = await FindTrackAsync(id, context, db, cancellationToken);
        if (track is null)
            return error!;
        var ass = await ConvertAsync(db, track, subtitles, partSubtitles, SubtitleOutput.Ass, cancellationToken);
        if (ass.Path is null)
            return ConversionProblem(ass);
        var kind = SubtitleTypesetting.Classify(track.Stream.Codec, await File.ReadAllTextAsync(ass.Path, cancellationToken));
        if (kind == TypesettingKind.Plain)
            return TypedResults.Ok(new SubtitleInfo(false, []));
        var token = context.Request.Query["st"].ToString();
        var attached = new List<SubtitleFont>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (file, path) in await VersionFilesAsync(db, track.VersionId, cancellationToken))
        {
            foreach (var font in await fonts.GetAsync(file.Id, path, cancellationToken))
            {
                if (seen.Add(font.Hash))
                    attached.Add(new SubtitleFont(MediaPaths.SubtitleFont(id, font.Hash, token), font.Names, font.Size));
            }
        }
        var typeset = SubtitleTypesetting.IsTypeset(kind, attached.Count > 0);
        return TypedResults.Ok(new SubtitleInfo(typeset, typeset ? attached : []));
    }

    private static async Task<IResult> FontAsync(Guid id, string hash, HttpContext context, IDbContextFactory<SnugshelfDbContext> contexts,
        IFontAttachments fonts, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        var (track, error) = await FindTrackAsync(id, context, db, cancellationToken);
        if (track is null)
            return error!;
        if (!FontHash().IsMatch(hash))
            return FontNotFound();
        foreach (var (file, path) in await VersionFilesAsync(db, track.VersionId, cancellationToken))
        {
            if (await fonts.FindAsync(file.Id, path, hash, cancellationToken) is { } blob)
            {
                return TypedResults.PhysicalFile(blob.Path, FontAttachments.ContentType(blob.Font.Extension),
                    entityTag: new EntityTagHeaderValue($"\"{hash}\""));
            }
        }
        return FontNotFound();
    }

    /// <summary>A text subtitle track of the session's version with its checked source path.</summary>
    private sealed record SubtitleTrackSource(MediaStream Stream, Guid VersionId, string Path);

    /// <summary>
    /// Shared checks of every <c>/subtitles</c> route: track of the session's version (403), text format (image and unknown
    /// formats 404), source path below a folder of the library (404).
    /// </summary>
    private static async Task<(SubtitleTrackSource? Track, IResult? Error)> FindTrackAsync(Guid id, HttpContext context, SnugshelfDbContext db,
        CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        var stream = await db.MediaStreams.AsNoTracking().Where(s => s.Id == id && s.Type == MediaStreamType.Subtitle)
            .Join(db.MediaFiles, s => s.MediaFileId, f => f.Id,
                (s, f) => new { Stream = s, s.Codec, s.ExternalPath, f.MediaVersionId, f.Path, f.MissingSince, f.LibraryFolderId })
            .SingleOrDefaultAsync(cancellationToken);
        if (stream is null || stream.MissingSince is not null)
            return (null, SubtitleNotFound());
        if (stream.MediaVersionId != session.MediaVersionId)
            return (null, MediaSessionFilter.NotInSession());
        var format = MediaCodecNames.FromProbe(MediaStreamType.Subtitle, stream.Codec);
        if (format is null || SubtitleFormats.IsImage(format))
            return (null, SubtitleNotFound());
        var external = !string.IsNullOrEmpty(stream.ExternalPath);
        if (await InLibraryAsync(db, stream.LibraryFolderId, external ? stream.ExternalPath! : stream.Path, cancellationToken) is not { } path)
            return (null, SubtitleNotFound());
        return (new SubtitleTrackSource(stream.Stream, stream.MediaVersionId, path), null);
    }

    private static async Task<SubtitleFile> ConvertAsync(SnugshelfDbContext db, SubtitleTrackSource track, ISubtitleCache subtitles,
        IPartSubtitles partSubtitles, SubtitleOutput output, CancellationToken cancellationToken) =>
        await db.MediaFiles.CountAsync(f => f.MediaVersionId == track.VersionId, cancellationToken) > 1
            ? await PartsAsync(db, track.Stream.Id, track.VersionId, partSubtitles, output, cancellationToken)
            : await subtitles.GetAsync(SubtitleSource.Of(track.Stream, track.Path, await VideoOfAsync(db, track.Stream.MediaFileId, cancellationToken)),
                cancellationToken, output);

    /// <summary>A missing source or incompatible parts (ASS merge) answer 404, a failed conversion 500.</summary>
    private static IResult ConversionProblem(SubtitleFile result) =>
        result.Error is SubtitleFile.SourceMissing or PartSubtitles.Incompatible
            ? SubtitleNotFound()
            : ApiProblem.Create(StatusCodes.Status500InternalServerError, ProblemCodes.InternalError, "The subtitle could not be converted.",
                text: ProblemText.Of("problems.server.internal_error.playback_subtitle"));

    /// <summary>Present files of the version in part order with their checked paths; a missing part or one outside the library is skipped.</summary>
    private static async Task<List<(MediaFile File, string Path)>> VersionFilesAsync(SnugshelfDbContext db, Guid versionId, CancellationToken cancellationToken)
    {
        var version = await db.MediaVersions.AsNoTracking().Include(v => v.Files).SingleAsync(v => v.Id == versionId, cancellationToken);
        var files = new List<(MediaFile File, string Path)>();
        foreach (var file in MediaParts.Ordered(version))
        {
            if (file.MissingSince is null && await InLibraryAsync(db, file.LibraryFolderId, file.Path, cancellationToken) is { } path)
                files.Add((file, path));
        }
        return files;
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
        SubtitleOutput output, CancellationToken cancellationToken)
    {
        var version = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .SingleAsync(v => v.Id == versionId, cancellationToken);
        var stream = version.Files.SelectMany(f => f.Streams).Single(s => s.Id == streamId);
        var parts = new List<SubtitlePart>();
        foreach (var (part, file) in PartSubtitles.PartsOf(version, stream).Zip(MediaParts.Ordered(version)))
        {
            if (await InLibraryAsync(db, file.LibraryFolderId, part.MediaPath, cancellationToken) is not { } media)
                return SubtitleFile.Fail(SubtitleFile.SourceMissing);
            SubtitleSource? source = null;
            if (part.Source is { } raw)
            {
                if (await InLibraryAsync(db, file.LibraryFolderId, raw.Path, cancellationToken) is not { } checkedPath)
                    return SubtitleFile.Fail(SubtitleFile.SourceMissing);
                source = raw with { Path = checkedPath };
            }
            parts.Add(new SubtitlePart(media, source));
        }
        return await partSubtitles.GetAsync(streamId, parts, cancellationToken, output);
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

    private static IResult FileNotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "File not found.", text: ProblemText.Of("problems.request.not_found.playback_file"));

    private static IResult SubtitleNotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Subtitle not found.", text: ProblemText.Of("problems.request.not_found.playback_subtitle"));

    private static IResult FontNotFound() =>
        ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Font not found.", text: ProblemText.Of("problems.request.not_found.playback_font"));

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex FontHash();
}
