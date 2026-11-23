using System.Globalization;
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
public sealed record SubtitleSource(Guid StreamId, string Path, int? StreamIndex, string? Demuxer = null, double? FrameRate = null)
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
        return new SubtitleSource(subtitle.Id, path, external ? null : subtitle.Index, demuxer, rate);
    }
}

/// <summary>Ergebnis von <see cref="ISubtitleCache.GetAsync"/>: Pfad der fertigen WebVTT-Datei oder ein Fehler.</summary>
public sealed record SubtitleFile(string? Path, string? Error)
{
    public static SubtitleFile Ok(string path) => new(path, null);

    public static SubtitleFile Fail(string error) => new(null, error);
}

/// <summary>Text-Untertitel als WebVTT aus dem Cache unter <c>{Paths:Cache}/subtitles</c> (PLAYBACK „Untertitel“, Review M-6).</summary>
public interface ISubtitleCache
{
    /// <summary>Ordner des Caches.</summary>
    string Root { get; }

    Task<SubtitleFile> GetAsync(SubtitleSource source, CancellationToken cancellationToken);
}

/// <summary>
/// Wandelt SRT, ASS und eingebettete Text-Spuren per ffmpeg nach WebVTT (<c>-threads 2</c>). Schlüssel je Spur und mtime
/// der Quelle (<c>{streamId}-{mtime}.vtt</c>), Schreiben über eine temporäre Datei und <c>rename</c>, höchstens ein Prozess
/// je Schlüssel zugleich (die übrigen warten auf dieselbe Aufgabe statt eines <c>SemaphoreSlim</c>, so startet auch ein
/// abgebrochener erster Abruf keinen zweiten Prozess). Der Prozess läuft ohne das Token des Requests bis
/// <see cref="Timeout"/> weiter, damit ein abgebrochener Abruf den Cache für den nächsten füllt. Ein Treffer setzt die
/// mtime der Cache-Datei höchstens einmal am Tag neu, <see cref="SubtitleCacheStep"/> löscht nach 30 Tagen ohne Zugriff.
/// </summary>
public sealed partial class SubtitleCache(SnugshelfSettings settings, TimeProvider time, ILogger<SubtitleCache> logger) : ISubtitleCache
{
    /// <summary>Obergrenze je Umwandlung. Eingebettete Spuren lesen die ganze Datei (Messwert in <c>Streaming/CLAUDE.md</c>).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan TouchInterval = TimeSpan.FromDays(1);

    private readonly Dictionary<string, Task<SubtitleFile>> _running = new(StringComparer.Ordinal);
    private long _conversions;

    public string Root => System.IO.Path.Combine(settings.Paths.Cache, "subtitles");

    /// <summary>Gestartete ffmpeg-Prozesse seit dem Start (Tests).</summary>
    public long Conversions => Interlocked.Read(ref _conversions);

    public async Task<SubtitleFile> GetAsync(SubtitleSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var info = new FileInfo(source.Path);
        if (!info.Exists)
            return SubtitleFile.Fail("source missing");
        var key = $"{source.StreamId:N}-{info.LastWriteTimeUtc.Ticks.ToString("x", CultureInfo.InvariantCulture)}";
        // Die Bildrate kommt beim Bestand erst mit stream-details: dann eine neue Datei statt der mit 23,976 umgewandelten.
        if (source.FrameRate is { } fps)
            key += "-" + Math.Round(fps * 1000).ToString(CultureInfo.InvariantCulture);
        var target = System.IO.Path.Combine(Root, key + ".vtt");
        if (Hit(target))
            return SubtitleFile.Ok(target);

        // Ein Prozess je Schlüssel: alle Abrufe warten auf dieselbe Umwandlung (auch wenn der erste abbricht).
        Task<SubtitleFile> running;
        lock (_running)
        {
            if (!_running.TryGetValue(key, out running!))
            {
                running = RunOnceAsync(key, source, target);
                _running[key] = running;
            }
        }
        return await running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SubtitleFile> RunOnceAsync(string key, SubtitleSource source, string target)
    {
        try
        {
            await Task.Yield();
            return Hit(target) ? SubtitleFile.Ok(target) : await ConvertAsync(source, target).ConfigureAwait(false);
        }
        finally
        {
            lock (_running)
                _running.Remove(key);
        }
    }

    private async Task<SubtitleFile> ConvertAsync(SubtitleSource source, string target)
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return SubtitleFile.Fail("ffmpeg not found");
        Directory.CreateDirectory(Root);
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var map = source.StreamIndex is { } index ? $"0:{index.ToString(CultureInfo.InvariantCulture)}" : "0:s:0";
        List<string> args = ["-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2"];
        if (source.Demuxer is { } demuxer)
            args.AddRange(["-f", demuxer]);
        if (source.FrameRate is { } fps)
            args.AddRange(["-subfps", fps.ToString("R", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", source.Path, "-map", map, "-c:s", "webvtt", "-f", "webvtt", temp]);
        Interlocked.Increment(ref _conversions);
        try
        {
            var result = await FfmpegTools.RunAsync(ffmpeg, args, Timeout, CancellationToken.None).ConfigureAwait(false);
            if (result.TimedOut || result.ExitCode != 0 || !File.Exists(temp))
            {
                var error = result.TimedOut ? "timeout" : FirstLine(result.Errors);
                LogConversionFailed(logger, source.StreamId, error);
                return SubtitleFile.Fail(error);
            }
            File.Move(temp, target, overwrite: true);
            return SubtitleFile.Ok(target);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    private bool Hit(string target)
    {
        var info = new FileInfo(target);
        if (!info.Exists)
            return false;
        var now = time.GetUtcNow().UtcDateTime;
        if (now - info.LastWriteTimeUtc > TouchInterval)
        {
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
