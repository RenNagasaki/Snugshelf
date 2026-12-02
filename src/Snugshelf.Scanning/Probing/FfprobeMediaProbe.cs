using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Snugshelf.Scanning.Probing;

/// <summary>
/// ffprobe aus jellyfin-ffmpeg (<c>/usr/lib/jellyfin-ffmpeg/ffprobe</c>, DEPLOYMENT), sonst aus dem <c>PATH</c> (Entwicklung).
/// Fehlt es ganz, meldet der Scan das einmal im Log und legt Dateien ohne Spuren an.
/// </summary>
public sealed partial class FfprobeMediaProbe : IMediaProbe
{
    public const string JellyfinPath = "/usr/lib/jellyfin-ffmpeg/ffprobe";

    /// <summary>Obergrenze je Datei. Eine hängende Netzwerkfreigabe darf den Scan nicht ewig blockieren.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    /// <summary>Cap on ffprobe's stdout in characters (about 64 MiB as a .NET string); beyond it the file is unreadable.</summary>
    public const int MaxOutputChars = 32 * 1024 * 1024;

    private readonly ILogger<FfprobeMediaProbe> _logger;
    private readonly Lazy<string?> _executable;
    private readonly TimeSpan _timeout;
    private readonly int _maxOutputChars;
    private int _missingLogged;

    public FfprobeMediaProbe(ILogger<FfprobeMediaProbe> logger)
        : this(logger, Locate, Timeout, MaxOutputChars)
    {
    }

    internal FfprobeMediaProbe(ILogger<FfprobeMediaProbe> logger, Func<string?> locate, TimeSpan timeout, int maxOutputChars)
    {
        _logger = logger;
        _executable = new Lazy<string?>(locate);
        _timeout = timeout;
        _maxOutputChars = maxOutputChars;
    }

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

    internal static IReadOnlyList<string> Arguments(string path) =>
        ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_chapters", "--", path];

    public async Task<ProbeResult?> ProbeAsync(string path, CancellationToken cancellationToken) =>
        (await TryProbeAsync(path, cancellationToken).ConfigureAwait(false)).Result;

    public async Task<ProbeAttempt> TryProbeAsync(string path, CancellationToken cancellationToken)
    {
        if (_executable.Value is not { } executable)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
                LogMissing(_logger);
            return new ProbeAttempt(ProbeStatus.Unavailable, null);
        }

        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in Arguments(path))
            start.ArgumentList.Add(argument);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception exception)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
                LogNotStartable(_logger, executable, exception.Message);
            return new ProbeAttempt(ProbeStatus.Unavailable, null);
        }

        // A blocked pipe read does not reliably observe the token; killing the process ends it.
        using var killOnCancel = timeout.Token.Register(() => Kill(process));
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var json = await ReadCappedAsync(process.StandardOutput, _maxOutputChars, timeout.Token).ConfigureAwait(false);
            if (json is null)
            {
                Kill(process);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await DrainAsync(errors, cancellationToken).ConfigureAwait(false);
                LogOutputTooLarge(_logger, path, _maxOutputChars);
                return new ProbeAttempt(ProbeStatus.Unreadable, null);
            }
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var error = await errors.ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                LogFailed(_logger, path, process.ExitCode, error.Length > 500 ? error[..500] : error);
                return new ProbeAttempt(ProbeStatus.Unreadable, null);
            }
            if (FfprobeOutput.Parse(json, path, out var droppedChapters) is not { } result)
            {
                LogUnparsable(_logger, path);
                return new ProbeAttempt(ProbeStatus.Unreadable, null);
            }
            if (droppedChapters > 0)
                LogChaptersDropped(_logger, path, droppedChapters);
            return new ProbeAttempt(ProbeStatus.Ok, result);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Kill(process);
            LogTimeout(_logger, path);
            return new ProbeAttempt(ProbeStatus.TimedOut, null);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
        catch (Exception exception)
        {
            Kill(process);
            LogError(_logger, path, exception.Message);
            return new ProbeAttempt(ProbeStatus.Unreadable, null);
        }
    }

    /// <summary>The whole text, or <c>null</c> as soon as more than <paramref name="maxChars"/> characters arrived.</summary>
    internal static async Task<string?> ReadCappedAsync(TextReader reader, int maxChars, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var buffer = new char[16 * 1024];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0)
                return text.ToString();
            if (text.Length + read > maxChars)
                return null;
            text.Append(buffer, 0, read);
        }
    }

    private static async Task DrainAsync(Task<string> errors, CancellationToken cancellationToken)
    {
        try
        {
            await errors.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The timeout fired after the kill; the file is unreadable either way.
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe at {Executable} could not be started ({Error}), files are added without stream information")]
    private static partial void LogNotStartable(ILogger logger, string executable, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe output for {Path} exceeds {MaxChars} characters, the file is treated as unreadable")]
    private static partial void LogOutputTooLarge(ILogger logger, string path, int maxChars);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe output for {Path} is not valid JSON")]
    private static partial void LogUnparsable(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ffprobe failed for {Path}: {Error}")]
    private static partial void LogError(ILogger logger, string path, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} chapters of {Path} beyond the limit of 1000 were dropped")]
    private static partial void LogChaptersDropped(ILogger logger, string path, int count);
}
