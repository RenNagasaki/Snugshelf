using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Subtitles;

/// <summary>
/// Quelle einer Text-Untertitelspur: <see cref="Path"/> ist die Mediendatei (eingebettet, <see cref="StreamIndex"/> =
/// ffprobe-Index) oder die externe Datei (<see cref="StreamIndex"/> leer). Der Aufrufer hat den Pfad gegen die
/// Bibliotheksordner geprüft. <see cref="Demuxer"/> erzwingt das Eingabeformat (<c>-f</c>, externe MicroDVD/SubViewer,
/// D89), <see cref="FrameRate"/> ist die Bildrate des Videos für MicroDVD (<c>-subfps</c>, eine Kopfzeile <c>{1}{1}25</c>
/// in der Datei geht bei FFmpeg vor).
/// </summary>
/// <see cref="Codec"/> is the ffprobe codec name (an ASS/SSA source keeps its script, D134), <see cref="Language"/> the
/// track language (code page of an external file that is not UTF-8).
public sealed record SubtitleSource(Guid StreamId, string Path, int? StreamIndex, string? Demuxer = null, double? FrameRate = null,
    string? Codec = null, string? Language = null)
{
    /// <summary>
    /// Quelle der Spur <paramref name="subtitle"/>: <paramref name="path"/> ist der geprüfte Pfad (externe Datei oder
    /// Mediendatei), <paramref name="video"/> die Videospur derselben Datei (für die Bildrate), <c>null</c> = unbekannt.
    /// </summary>
    public static SubtitleSource Of(MediaStream subtitle, string path, MediaStream? video)
    {
        ArgumentNullException.ThrowIfNull(subtitle);
        var external = !string.IsNullOrEmpty(subtitle.ExternalPath);
        var demuxer = external ? SubtitleCodecs.ForcedDemuxer(subtitle.Codec) : null;
        double? rate = demuxer == SubtitleCodecs.MicroDvd && video?.FrameRate is > 0 and var fps ? fps : null;
        return new SubtitleSource(subtitle.Id, path, external ? null : subtitle.Index, demuxer, rate, subtitle.Codec, subtitle.Language);
    }

    /// <summary>External file (no stream index in a media file).</summary>
    public bool External => StreamIndex is null;

    /// <summary>The source is an ASS/SSA script.</summary>
    public bool AssSource => MediaCodecNames.FromProbe(MediaStreamType.Subtitle, Codec) == SubtitleFormats.Ass;
}

/// <summary>Output format of <see cref="ISubtitleCache"/>.</summary>
public enum SubtitleOutput
{
    WebVtt,
    Ass,
}

/// <summary>Result of <see cref="ISubtitleCache.GetAsync"/>: path of the finished file or an error.</summary>
public sealed record SubtitleFile(string? Path, string? Error)
{
    public const string SourceMissing = "source missing";

    public static SubtitleFile Ok(string path) => new(path, null);

    public static SubtitleFile Fail(string error) => new(null, error);
}

/// <summary>Text subtitles as WebVTT and ASS from the cache under <c>{Paths:Cache}/subtitles</c> (PLAYBACK "Subtitles", Review M-6, D134).</summary>
public interface ISubtitleCache
{
    /// <summary>Ordner des Caches.</summary>
    string Root { get; }

    Task<SubtitleFile> GetAsync(SubtitleSource source, CancellationToken cancellationToken, SubtitleOutput output = SubtitleOutput.WebVtt);
}

/// <summary>
/// Converts SRT, ASS and embedded text tracks with ffmpeg (<c>-threads 2</c>) to WebVTT and ASS in one run (one read of the
/// media file, D134): an embedded ASS/SSA track is copied (<c>-c:s copy -f ass</c>), every other codec encoded with
/// <c>-c:s ass</c>, an external ASS/SSA is stored from its text. External files go through <see cref="SubtitleCharset"/>
/// and reach ffmpeg as a UTF-8 copy inside the cache folder. Key per track and source mtime
/// (<c>{streamId}-{mtime}[-fps].vtt|.ass</c>), hit check per output (a miss converts only the missing outputs), writing
/// via a temporary file and <c>rename</c>, at most one process per key (the others wait for the same task instead of a
/// <c>SemaphoreSlim</c>, so an aborted first request starts no second process). The process keeps running without the
/// request token until <see cref="Timeout"/>, so an aborted request fills the cache for the next one. If the run with
/// both outputs fails, one retry with the WebVTT-only command caches the <c>.vtt</c>, the <c>.ass</c> stays a failure.
/// A hit renews the mtime of the key's files at most once a day, <see cref="SubtitleCacheStep"/> deletes after 30 days
/// without access.
/// </summary>
public sealed partial class SubtitleCache(SnugshelfSettings settings, TimeProvider time, ILogger<SubtitleCache> logger) : ISubtitleCache
{
    /// <summary>Obergrenze je Umwandlung. Eingebettete Spuren lesen die ganze Datei (Messwert in <c>Streaming/CLAUDE.md</c>).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan TouchInterval = TimeSpan.FromDays(1);

    private static readonly SubtitleOutput[] Outputs = [SubtitleOutput.WebVtt, SubtitleOutput.Ass];

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Dictionary<string, Task<IReadOnlyDictionary<SubtitleOutput, SubtitleFile>>> _running = new(StringComparer.Ordinal);
    private long _conversions;

    public string Root => System.IO.Path.Combine(settings.Paths.Cache, "subtitles");

    /// <summary>Gestartete ffmpeg-Prozesse seit dem Start (Tests).</summary>
    public long Conversions => Interlocked.Read(ref _conversions);

    public static string Extension(SubtitleOutput output) => output == SubtitleOutput.Ass ? ".ass" : ".vtt";

    public async Task<SubtitleFile> GetAsync(SubtitleSource source, CancellationToken cancellationToken, SubtitleOutput output = SubtitleOutput.WebVtt)
    {
        ArgumentNullException.ThrowIfNull(source);
        var info = new FileInfo(source.Path);
        if (!info.Exists)
            return SubtitleFile.Fail(SubtitleFile.SourceMissing);
        var key = $"{source.StreamId:N}-{info.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture)}";
        // Die Bildrate kommt beim Bestand erst mit stream-details: dann eine neue Datei statt der mit 23,976 umgewandelten.
        if (source.FrameRate is { } fps)
            key += "-" + Math.Round(fps * 1000).ToString(CultureInfo.InvariantCulture);
        var target = PathOf(key, output);
        if (Hit(key, target))
            return SubtitleFile.Ok(target);

        // Ein Prozess je Schlüssel: alle Abrufe warten auf dieselbe Umwandlung (auch wenn der erste abbricht).
        Task<IReadOnlyDictionary<SubtitleOutput, SubtitleFile>> running;
        lock (_running)
        {
            if (!_running.TryGetValue(key, out running!))
            {
                running = RunOnceAsync(key, source);
                _running[key] = running;
            }
        }
        var results = await running.WaitAsync(cancellationToken).ConfigureAwait(false);
        return results[output];
    }

    private string PathOf(string key, SubtitleOutput output) => System.IO.Path.Combine(Root, key + Extension(output));

    private async Task<IReadOnlyDictionary<SubtitleOutput, SubtitleFile>> RunOnceAsync(string key, SubtitleSource source)
    {
        try
        {
            await Task.Yield();
            var results = new Dictionary<SubtitleOutput, SubtitleFile>();
            var missing = new List<SubtitleOutput>();
            foreach (var output in Outputs)
            {
                var target = PathOf(key, output);
                if (Hit(key, target))
                    results[output] = SubtitleFile.Ok(target);
                else
                    missing.Add(output);
            }
            if (missing.Count > 0)
            {
                foreach (var (output, result) in await ConvertAsync(key, source, missing).ConfigureAwait(false))
                    results[output] = result;
            }
            return results;
        }
        finally
        {
            lock (_running)
                _running.Remove(key);
        }
    }

    private async Task<Dictionary<SubtitleOutput, SubtitleFile>> ConvertAsync(string key, SubtitleSource source, List<SubtitleOutput> missing)
    {
        Directory.CreateDirectory(Root);
        var results = new Dictionary<SubtitleOutput, SubtitleFile>();
        var input = source.Path;
        string? copy = null;
        try
        {
            if (source.External)
            {
                var bytes = await File.ReadAllBytesAsync(source.Path).ConfigureAwait(false);
                var decoded = SubtitleCharset.Decode(bytes, source.Language);
                var utf8 = decoded.IsUtf8 ? bytes : Utf8.GetBytes(decoded.Text);
                if (source.AssSource && missing.Remove(SubtitleOutput.Ass))
                    results[SubtitleOutput.Ass] = await StoreAsync(PathOf(key, SubtitleOutput.Ass), utf8).ConfigureAwait(false);
                if (missing.Count > 0)
                {
                    copy = System.IO.Path.Combine(Root, $"{key}.{Guid.NewGuid():N}.tmp{System.IO.Path.GetExtension(source.Path)}");
                    await File.WriteAllBytesAsync(copy, utf8).ConfigureAwait(false);
                    input = copy;
                }
            }
            if (missing.Count == 0)
                return results;
            var error = await RunAsync(key, source, input, missing).ConfigureAwait(false);
            if (error is not null && missing.Count > 1)
            {
                var retry = await RunAsync(key, source, input, [SubtitleOutput.WebVtt]).ConfigureAwait(false);
                results[SubtitleOutput.WebVtt] = retry is null ? SubtitleFile.Ok(PathOf(key, SubtitleOutput.WebVtt)) : SubtitleFile.Fail(retry);
                results[SubtitleOutput.Ass] = SubtitleFile.Fail(error);
                return results;
            }
            foreach (var output in missing)
                results[output] = error is null ? SubtitleFile.Ok(PathOf(key, output)) : SubtitleFile.Fail(error);
            return results;
        }
        finally
        {
            if (copy is not null)
                TryDelete(copy);
        }
    }

    private async Task<SubtitleFile> StoreAsync(string target, byte[] bytes)
    {
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes).ConfigureAwait(false);
            File.Move(temp, target, overwrite: true);
            return SubtitleFile.Ok(target);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>One ffmpeg run writing every output of <paramref name="outputs"/>: <c>null</c> on success, otherwise the error.</summary>
    private async Task<string?> RunAsync(string key, SubtitleSource source, string input, IReadOnlyList<SubtitleOutput> outputs)
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return "ffmpeg not found";
        var map = source.StreamIndex is { } index ? $"0:{index.ToString(CultureInfo.InvariantCulture)}" : "0:s:0";
        List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2"];
        if (source.Demuxer is { } demuxer)
            args.AddRange(["-f", demuxer]);
        if (source.FrameRate is { } fps)
            args.AddRange(["-subfps", fps.ToString("R", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", input]);
        var temps = outputs.ToDictionary(o => o, o => PathOf(key, o) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        foreach (var output in outputs)
        {
            args.AddRange(output == SubtitleOutput.Ass
                ? ["-map", map, "-c:s", source.AssSource && !source.External ? "copy" : "ass", "-f", "ass", temps[output]]
                : ["-map", map, "-c:s", "webvtt", "-f", "webvtt", temps[output]]);
        }
        Interlocked.Increment(ref _conversions);
        try
        {
            var result = await FfmpegTools.RunAsync(ffmpeg, args, Timeout, CancellationToken.None).ConfigureAwait(false);
            if (result.TimedOut || result.ExitCode != 0 || temps.Values.Any(t => !File.Exists(t)))
            {
                var error = result.TimedOut ? "timeout" : FirstLine(result.Errors);
                LogConversionFailed(logger, source.StreamId, error);
                return error;
            }
            foreach (var (output, temp) in temps)
                File.Move(temp, PathOf(key, output), overwrite: true);
            return null;
        }
        finally
        {
            foreach (var temp in temps.Values)
                TryDelete(temp);
        }
    }

    /// <summary>A hit renews the mtime of every file of the key, so the outputs of a track expire together.</summary>
    private bool Hit(string key, string target)
    {
        if (!File.Exists(target))
            return false;
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var output in Outputs)
        {
            var info = new FileInfo(PathOf(key, output));
            if (!info.Exists || now - info.LastWriteTimeUtc <= TouchInterval)
                continue;
            try
            {
                info.LastWriteTimeUtc = now;
            }
            catch (IOException)
            {
                // Gleichzeitig gelöscht: der nächste Abruf wandelt neu um.
            }
            catch (UnauthorizedAccessException)
            {
                // Nur lesbar: der Eintrag fällt nach 30 Tagen weg und entsteht neu.
            }
        }
        return true;
    }

    private static string FirstLine(string errors)
    {
        var line = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "ffmpeg failed";
        return line.Length > 200 ? line[..200] : line;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Bleibt liegen, SubtitleCacheStep räumt alte temporäre Dateien.
        }
        catch (UnauthorizedAccessException)
        {
            // Ebenso.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Subtitle conversion of stream {StreamId} failed: {Error}")]
    private static partial void LogConversionFailed(ILogger logger, Guid streamId, string error);
}
