using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;
using Snugshelf.Server.Playback;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Server.Api;

/// <summary>
/// <c>/stream/{sessionId}/{st}/…</c>: HLS-fMP4 für Remux und Transcode, Eigentümer <c>m3-transcode</c> (D81, B-6). Das Token
/// steht als Pfadsegment, damit relative URIs in Playlists funktionieren. Prüfung über <see cref="MediaSessionFilter"/>
/// (fremde Session im Pfad → 401), dann <see cref="IHlsStreams"/>: <c>master.m3u8</c>, <c>main.m3u8</c> (VOD, alle
/// Segmente), <c>init.mp4</c>, <c>{n}.m4s</c>. Playlists mit <c>Cache-Control: no-store</c>, Segmente <c>private, max-age</c>.
/// Every file sits below the revision segment <c>{rev}</c> (<see cref="StreamRevision"/>): a stream-relevant decision
/// change gives new URLs, a request with another revision than the current decision answers 404 without starting FFmpeg.
/// </summary>
public static class StreamEndpoints
{
    public static RouteGroupBuilder MapStreamEndpoints(this RouteGroupBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);
        api.MapGet("/stream/{sessionId:guid}/{st}/{**path}", StreamAsync)
            .WithTags("Media")
            .WithName("getStream")
            .WithSummary("HLS playlist or segment of a remux or transcode session. The token is a path segment, no header.")
            .WithDescription("Paths: {rev}/master.m3u8, {rev}/main.m3u8, {rev}/init.mp4, {rev}/{n}.m4s. {rev} is the revision of the "
                + "session's current stream decision: an audio, quality, mode or burned-in subtitle change gives a new revision, "
                + "a subtitle beside the stream does not. 401 media.token_invalid, playback.session_ended. "
                + "404 request.not_found (also an outdated revision: decide again). 429 playback.limit_reached, playback.transcode_space. "
                + "503 server.unavailable.")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicies.Media)
            .AddEndpointFilter<MediaSessionFilter>()
            .Produces<string>(StatusCodes.Status200OK, "application/vnd.apple.mpegurl", "video/mp4")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        return api;
    }

    private static async Task<IResult> StreamAsync(Guid sessionId, string st, string? path, HttpContext context, IHlsStreams streams,
        CancellationToken cancellationToken)
    {
        var session = MediaSessionFilter.Session(context)!;
        if (StreamRevision.FileOf(path, session.Decision) is not { } file)
            return ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Not found.");
        var response = await streams.GetAsync(new HlsSessionInfo(session.SessionId, session.MediaVersionId, session.Decision), file, cancellationToken);
        switch (response)
        {
            case HlsResponse.Playlist playlist:
                context.Response.Headers.CacheControl = "no-store";
                return Results.Text(playlist.Content, "application/vnd.apple.mpegurl");
            case HlsResponse.Files files:
                return await FilesResult.OpenAsync(files.Paths, "private, max-age=3600") is { } result
                    ? result
                    : ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Segment not found.", text: ProblemText.Of("problems.request.not_found.playback_segment"));
            case HlsResponse.NoSpace:
                return ApiProblem.Create(StatusCodes.Status429TooManyRequests, PlaybackErrors.TranscodeSpace, "There is not enough space for a new transcode.");
            case HlsResponse.Unavailable:
                ApiProblem.SetRetryAfter(context.Response, TimeSpan.FromSeconds(2));
                return ApiProblem.Create(StatusCodes.Status503ServiceUnavailable, ProblemCodes.Unavailable, "The segment is not available yet.",
                    text: ProblemText.Of("problems.server.unavailable.playback_segment"));
            default:
                return ApiProblem.Create(StatusCodes.Status404NotFound, ProblemCodes.NotFound, "Not found.");
        }
    }

    /// <summary>
    /// Init-Segment oder Segment aus einer oder mehreren Fragment-Dateien. Alle Dateien werden vor dem Antworten geöffnet:
    /// Löscht das Fenster eine danach, liest der offene Handle weiter.
    /// Shared with <see cref="LiveStreamEndpoints"/>, which passes its own <c>Cache-Control</c>.
    /// </summary>
    internal sealed class FilesResult : IResult, IAsyncDisposable
    {
        private readonly List<FileStream> _files;
        private readonly string _cacheControl;

        private FilesResult(List<FileStream> files, string cacheControl)
        {
            _files = files;
            _cacheControl = cacheControl;
        }

        public static async Task<FilesResult?> OpenAsync(IReadOnlyList<string> paths, string cacheControl)
        {
            var files = new List<FileStream>(paths.Count);
            try
            {
                foreach (var path in paths)
                    files.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true));
                return new FilesResult(files, cacheControl);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException)
            {
                foreach (var file in files)
                    await file.DisposeAsync();
                return null;
            }
        }

        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            try
            {
                var response = httpContext.Response;
                response.ContentType = "video/mp4";
                response.ContentLength = _files.Sum(f => f.Length);
                response.Headers.CacheControl = _cacheControl;
                foreach (var file in _files)
                    await file.CopyToAsync(response.Body, httpContext.RequestAborted);
            }
            finally
            {
                await DisposeAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var file in _files)
                await file.DisposeAsync();
            _files.Clear();
        }
    }
}
