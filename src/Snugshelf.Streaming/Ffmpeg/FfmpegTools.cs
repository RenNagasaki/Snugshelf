using System.Diagnostics;
using System.Text;

namespace Snugshelf.Streaming.Ffmpeg;

/// <summary>
/// ffmpeg und ffprobe aus jellyfin-ffmpeg (<c>/usr/lib/jellyfin-ffmpeg/</c>, DEPLOYMENT), sonst aus dem <c>PATH</c>
/// (Entwicklung), und ein Prozess-Helfer für die Wiedergabe (M3 Welle 0b, Review 2026-11-23 B-9): <c>m3-direct</c>
/// (Untertitel nach WebVTT), <c>m3-transcode</c> (HLS) und Tests nutzen dieselbe Stelle. Der Scanner hat einen eigenen
/// Locator für ffprobe (anderes Modul, Zusammenlegen im Nachzug).
/// </summary>
public static class FfmpegTools
{
    public const string JellyfinDirectory = "/usr/lib/jellyfin-ffmpeg";

    /// <summary>Höchstens so viele Zeichen von stderr bleiben im Ergebnis (das Ende zählt, dort steht der Fehler).</summary>
    public const int MaxErrorChars = 8_192;

    private static readonly Lazy<string?> FfmpegPath = new(() => Locate("ffmpeg"));
    private static readonly Lazy<string?> FfprobePath = new(() => Locate("ffprobe"));

    /// <summary>Pfad von ffmpeg oder <c>null</c>.</summary>
    public static string? Ffmpeg => FfmpegPath.Value;

    /// <summary>Pfad von ffprobe oder <c>null</c>.</summary>
    public static string? Ffprobe => FfprobePath.Value;

    /// <summary>Sucht <paramref name="name"/> erst im jellyfin-ffmpeg-Ordner, dann im <c>PATH</c>.</summary>
    public static string? Locate(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var jellyfin = Path.Combine(JellyfinDirectory, name);
        if (File.Exists(jellyfin))
            return jellyfin;
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, file);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    /// <summary>
    /// Startet <paramref name="executable"/> mit <paramref name="arguments"/> (ohne Shell), liest stdout ganz und stderr bis
    /// <see cref="MaxErrorChars"/>, beendet bei Abbruch oder nach <paramref name="timeout"/> den ganzen Prozessbaum.
    /// Ein Abbruch über <paramref name="cancellationToken"/> wirft <see cref="OperationCanceledException"/>, ein Timeout
    /// liefert <see cref="ProcessResult.TimedOut"/>.
    /// </summary>
    public static Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        RunAsync(executable, arguments, timeout, lowPriority: false, cancellationToken);

    /// <summary>Wie oben, mit <paramref name="lowPriority"/> läuft der Prozess unter niedriger Priorität (Hintergrundarbeit wie Trickplay, D126).</summary>
    public static async Task<ProcessResult> RunAsync(string executable, IEnumerable<string> arguments, TimeSpan timeout, bool lowPriority, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        using var process = new Process { StartInfo = start };
        process.Start();
        if (lowPriority)
            Lower(process);
        var errors = ReadTailAsync(process.StandardError, CancellationToken.None);
        try
        {
            var output = await process.StandardOutput.ReadToEndAsync(limit.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, output, await errors.ConfigureAwait(false), TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await errors.ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                throw;
            return new ProcessResult(-1, string.Empty, "timeout", TimedOut: true);
        }
    }

    /// <summary>
    /// Startet einen lang laufenden Prozess (HLS von <c>m3-transcode</c>) ohne Shell, stdin und stdout nicht umgeleitet.
    /// <c>Errors</c> liefert nach dem Ende das Ende von stderr (höchstens <see cref="MaxErrorChars"/>).
    /// </summary>
    public static (Process Process, Task<string> Errors) Start(string executable, IEnumerable<string> arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        var process = new Process { StartInfo = start };
        process.Start();
        return (process, ReadTailAsync(process.StandardError, CancellationToken.None));
    }

    /// <summary>Beendet den Prozess samt Kindern, ohne zu werfen.</summary>
    public static void Kill(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Schon beendet.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Kein Zugriff mehr, der Prozess ist weg.
        }
    }

    private static void Lower(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            // Schon beendet oder nicht erlaubt: läuft dann mit normaler Priorität.
        }
    }

    private static async Task<string> ReadTailAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var tail = new StringBuilder();
        var buffer = new char[4_096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > MaxErrorChars * 2)
                tail.Remove(0, tail.Length - MaxErrorChars);
        }
        return tail.Length > MaxErrorChars ? tail.ToString(tail.Length - MaxErrorChars, MaxErrorChars) : tail.ToString();
    }
}

/// <summary>Ergebnis von <see cref="FfmpegTools.RunAsync"/>. <see cref="Errors"/>: Ende von stderr.</summary>
public sealed record ProcessResult(int ExitCode, string Output, string Errors, bool TimedOut);
