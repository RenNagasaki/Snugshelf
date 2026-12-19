using System.Diagnostics;
using System.Globalization;
using System.Text;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>A fragment of a run on its frame grid: file in the run folder, first frame and frame count.</summary>
internal sealed record RunFragment(string File, long StartFrame, long Frames, string InitHash, int Process, long ProgramId);

/// <summary>
/// One FFmpeg process of one program (plan D-1): writes into its own sub-folder; <see cref="Collect"/> reads FFmpeg's
/// playlist and moves every listed fragment into the run folder. A fragment's first frame is the process start frame plus
/// the summed listed durations rounded to frames, so consecutive programs meet on the frame grid.
/// </summary>
internal sealed class ProgramProcess
{
    private static readonly TimeSpan GracefulStop = TimeSpan.FromSeconds(5);

    private readonly string _runFolder;
    private readonly int _fps;
    private int _listed;
    private double _seconds;
    private (uint TrackId, uint Timescale, uint DefaultDuration)? _video;
    private bool _disposed;
    private string _lastLine = "";

    private ProgramProcess(int index, ProgramSource source, DateTimeOffset start, long startFrame, long endFrame, string folder, string runFolder,
        string encoder, int fps, Process process)
    {
        Index = index;
        Source = source;
        Start = start;
        StartFrame = startFrame;
        EndFrame = endFrame;
        Folder = folder;
        _runFolder = runFolder;
        Encoder = encoder;
        _fps = fps;
        Process = process;
        ProcessId = process.Id;
    }

    public int Index { get; }

    public ProgramSource Source { get; }

    public DateTimeOffset Start { get; }

    public long StartFrame { get; }

    public long EndFrame { get; }

    public string Folder { get; }

    public string Encoder { get; }

    public Process Process { get; }

    public Task<string> Errors { get; private set; } = Task.FromResult("");

    public int ProcessId { get; }

    public string? InitHash { get; private set; }

    public string? InitPath { get; private set; }

    public long ProducedFrames { get; private set; }

    public bool Stopping { get; private set; }

    public bool Handled { get; set; }

    public bool HasExited
    {
        get
        {
            try
            {
                return Process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public static ProgramProcess Launch(int index, ProgramSource source, DateTimeOffset start, long startFrame, long endFrame, string folder,
        string runFolder, string encoder, int fps, ProgramCommandResult command, IReadOnlyList<string> arguments)
    {
        var ffmpeg = FfmpegTools.Ffmpeg ?? throw new InvalidOperationException("ffmpeg not found.");
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(folder);
        if (command.PartsList is { } parts)
            File.WriteAllText(Path.Combine(folder, ConcatList.FileName), parts);
        if (command.SubtitlePartsList is { } subtitleParts)
            File.WriteAllText(Path.Combine(folder, ConcatList.SubtitleFileName), subtitleParts);
        // Not FfmpegTools.Start: it hands stderr over only at exit, the behind-real-time warning needs the last line while running.
        var info = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        var process = new Process { StartInfo = info };
        process.Start();
        var created = new ProgramProcess(index, source, start, startFrame, endFrame, folder, runFolder, encoder, fps, process);
        created.Errors = created.ReadErrorsAsync(process.StandardError);
        return created;
    }

    /// <summary>The newest complete stderr line (a <c>-stats</c> progress line or an error), updated while FFmpeg runs.</summary>
    public string LastLine => Volatile.Read(ref _lastLine);

    /// <summary>Reads stderr to its end; lines end at a line feed or at the carriage return of a progress line. Returns the tail.</summary>
    private async Task<string> ReadErrorsAsync(StreamReader reader)
    {
        var tail = new StringBuilder();
        var line = new StringBuilder();
        var buffer = new char[4_096];
        int read;
        while ((read = await reader.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > FfmpegTools.MaxErrorChars * 2)
                tail.Remove(0, tail.Length - FfmpegTools.MaxErrorChars);
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] is '\r' or '\n')
                    Publish(line);
                else
                    line.Append(buffer[i]);
            }
        }
        Publish(line);
        return tail.Length > FfmpegTools.MaxErrorChars ? tail.ToString(tail.Length - FfmpegTools.MaxErrorChars, FfmpegTools.MaxErrorChars) : tail.ToString();
    }

    private void Publish(StringBuilder line)
    {
        var text = line.ToString().Trim();
        line.Clear();
        if (text.Length > 0)
            Volatile.Write(ref _lastLine, text);
    }

    /// <summary>Moves the fragments FFmpeg listed since the last call into the run folder; the first one also fixes the init hash.</summary>
    public List<RunFragment> Collect()
    {
        var found = new List<RunFragment>();
        var playlist = Path.Combine(Folder, ProgramCommand.PlaylistFile);
        string[] lines;
        try
        {
            if (!File.Exists(playlist))
                return found;
            lines = File.ReadAllLines(playlist);
        }
        catch (IOException)
        {
            return found;
        }
        var entries = new List<(double Duration, string Name)>();
        for (var i = 0; i + 1 < lines.Length; i++)
        {
            if (!lines[i].StartsWith("#EXTINF:", StringComparison.Ordinal))
                continue;
            var value = lines[i]["#EXTINF:".Length..].TrimEnd(',');
            var name = lines[i + 1].Trim();
            if (name.Length == 0 || name.StartsWith('#')
                || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
                break;
            entries.Add((duration, name));
        }
        for (var i = _listed; i < entries.Count; i++)
        {
            var (duration, name) = entries[i];
            var written = Path.Combine(Folder, name);
            if (!File.Exists(written))
                break;
            if (InitHash is null && !ReadInit())
                break;
            var target = Path.Combine(_runFolder, string.Create(CultureInfo.InvariantCulture, $"p{Source.ProgramId}-{Index}-{name}"));
            try
            {
                File.Move(written, target, overwrite: true);
            }
            catch (IOException)
            {
                break;
            }
            var first = StartFrame + (long)Math.Round(_seconds * _fps, MidpointRounding.AwayFromZero);
            _seconds += duration;
            var end = StartFrame + (long)Math.Round(_seconds * _fps, MidpointRounding.AwayFromZero);
            if (_video is { } video && ReadTimes(target, video) is { } times)
            {
                first = Frame(times.Start, video.Timescale);
                end = Frame(times.Start + times.Duration, video.Timescale);
                _seconds = (double)(end - StartFrame) / _fps;
            }
            first = Math.Max(first, StartFrame);
            end = Math.Min(end, EndFrame);
            ProducedFrames = end - StartFrame;
            found.Add(new RunFragment(target, first, end - first, InitHash!, Index, Source.ProgramId));
            _listed = i + 1;
        }
        return found;
    }

    /// <summary>Frame on the run's grid of an output time in timescale units (the output starts at 1 s, <c>-output_ts_offset</c>).</summary>
    private long Frame(long time, uint timescale) =>
        (long)Math.Round(((decimal)time / timescale - (decimal)HlsCommand.TimestampOffset) * _fps, MidpointRounding.AwayFromZero);

    private static (long Start, long Duration)? ReadTimes(string file, (uint TrackId, uint Timescale, uint DefaultDuration) video)
    {
        try
        {
            return FragmentTimes.Of(File.ReadAllBytes(file), video);
        }
        catch (Exception e) when (e is IOException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private bool ReadInit()
    {
        var init = Path.Combine(Folder, HlsCommand.InitFile);
        try
        {
            var bytes = File.ReadAllBytes(init);
            if (bytes.Length == 0)
                return false;
            InitHash = Runs.InitHash.Of(bytes);
            _video = FragmentTimes.VideoTrack(bytes);
            InitPath = Path.Combine(_runFolder, $"init-{InitHash}.mp4");
            if (!File.Exists(InitPath))
            {
                var temp = InitPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, InitPath, overwrite: true);
            }
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>SIGTERM plus SIGCONT, then a kill of the process tree after 5 s on the real clock; never throws.</summary>
    public async Task StopAsync()
    {
        Stopping = true;
        if (_disposed)
            return;
        if (!HasExited && ProcessSignals.Terminate(Process))
        {
            using var timeout = new CancellationTokenSource(GracefulStop);
            try
            {
                await Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Killed below.
            }
        }
        FfmpegTools.Kill(Process);
        try
        {
            await Process.WaitForExitAsync(CancellationToken.None).WaitAsync(GracefulStop).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The kill was sent; the process table entry goes with the dispose.
        }
    }

    /// <summary>Releases the process handle once the run is done with it; a later <see cref="StopAsync"/> does nothing.</summary>
    public void Dispose()
    {
        _disposed = true;
        Process.Dispose();
    }
}
