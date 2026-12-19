using System.Globalization;
using Snugshelf.Streaming.Ffmpeg;

namespace Snugshelf.Streaming.Trickplay;

/// <summary>
/// Zieht die Vorschaubilder einer Datei mit FFmpeg (D126): je Bild ein eigener Prozess mit <c>-ss</c> vor <c>-i</c>
/// (schneller Sprung zum Keyframe, nicht bildgenau), ein Thread, niedrige Priorität, Breite <see cref="TrickplayOptions.Width"/>.
/// Bilder ohne Ergebnis fallen weg, die übrigen werden lückenlos nummeriert. Scheitert schon das erste, bricht es ab
/// (eine kaputte Datei kostet sonst zehn Prozesse).
/// </summary>
public sealed class TrickplayExtractor(TrickplayFiles files, TrickplayOptions options)
{
    /// <summary>Zahl der Bilder (0 = gescheitert), danach liegen sie unter <see cref="TrickplayFiles.DirectoryOf"/>.</summary>
    public async Task<int> ExtractAsync(string ffmpeg, Guid versionId, string source, TimeSpan duration, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(ffmpeg);
        ArgumentException.ThrowIfNullOrEmpty(source);
        var temp = files.NewTempDirectory(versionId);
        var count = 0;
        try
        {
            for (var i = 0; i < options.Frames; i++)
            {
                var at = duration.TotalSeconds * (i + 0.5) / options.Frames;
                var output = Path.Combine(temp, count.ToString(CultureInfo.InvariantCulture) + ".jpg");
                var result = await FfmpegTools.RunAsync(ffmpeg, Arguments(source, at, output), options.FrameTimeout, lowPriority: true, cancellationToken)
                    .ConfigureAwait(false);
                if (result.ExitCode == 0 && new FileInfo(output) is { Exists: true, Length: > 0 })
                    count++;
                else if (i == 0)
                    break;
            }
            files.Commit(versionId, temp, count);
            return count;
        }
        catch
        {
            TrickplayFiles.TryDelete(temp);
            throw;
        }
    }

    private IEnumerable<string> Arguments(string source, double seconds, string output)
    {
        var inv = CultureInfo.InvariantCulture;
        return
        [
            "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "1", "-filter_threads", "1",
            "-ss", seconds.ToString("0.###", inv), "-i", source,
            "-map", "0:V:0", "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale={options.Width.ToString(inv)}:-2", "-q:v", options.Quality.ToString(inv), "-threads", "1",
            "-f", "image2", "-y", output,
        ];
    }
}
