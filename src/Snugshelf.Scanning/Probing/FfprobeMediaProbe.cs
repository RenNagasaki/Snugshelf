using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Snugshelf.Scanning.Probing;

/// <summary>
/// ffprobe aus jellyfin-ffmpeg (<c>/usr/lib/jellyfin-ffmpeg/ffprobe</c>, DEPLOYMENT), sonst aus dem <c>PATH</c> (Entwicklung).
/// Fehlt es ganz, meldet der Scan das einmal im Log und legt Dateien ohne Spuren an.
/// </summary>
public sealed partial class FfprobeMediaProbe(ILogger<FfprobeMediaProbe> logger) : IMediaProbe
{
    public const string JellyfinPath = "/usr/lib/jellyfin-ffmpeg/ffprobe";

    /// <summary>Obergrenze je Datei. Eine hängende Netzwerkfreigabe darf den Scan nicht ewig blockieren.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly Lazy<string?> _executable = new(Locate);
    private int _missingLogged;

    public static string? Locate()
    {
        if (File.Exists(JellyfinPath))
            return JellyfinPath;
        var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public async Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        if (_executable.Value is not { } executable)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
                LogMissing(logger);
            return null;
        }

        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "--", path })
            start.ArgumentList.Add(argument);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var json = await output.ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                LogFailed(logger, path, process.ExitCode, error.Length > 500 ? error[..500] : error);
                return null;
            }
            return FfprobeOutput.Parse(json, path);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            LogTimeout(logger, path);
            return null;
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Schon beendet.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe not found (expected at /usr/lib/jellyfin-ffmpeg/ffprobe or in PATH), files are added without stream information")]
    private static partial void LogMissing(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe failed for {Path} with exit code {ExitCode}: {Error}")]
    private static partial void LogFailed(ILogger logger, string path, int exitCode, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe timed out for {Path}")]
    private static partial void LogTimeout(ILogger logger, string path);
}
