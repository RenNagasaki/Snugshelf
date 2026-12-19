using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>Stellschrauben der FFmpeg-Prozesse ohne eigene Einstellung (Tests: <c>-threads 2</c>).</summary>
public sealed class TranscodeProcessOptions
{
    /// <summary><c>-threads</c> je Prozess, leer = FFmpeg entscheidet.</summary>
    public int? Threads { get; set; }

    /// <summary><c>-readrate</c> nach dem Anfangs-Burst.</summary>
    public double ReadRate { get; set; } = HlsCommand.DefaultReadRate;

    /// <summary>So lange ohne Abruf, dann endet der Prozess (PLAYBACK „Aufräumen“).</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>So lange wartet ein Segment-Abruf höchstens auf FFmpeg.</summary>
    public TimeSpan SegmentTimeout { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Zustand einer HLS-Session für Tests und Diagnose. <paramref name="Produced"/> = letztes fertige Fragment des Laufs,
/// <paramref name="ExitCode"/> nur nach dem Ende, <paramref name="RunSeconds"/> = Laufzeit des Prozesses (ohne Lauf <c>null</c>),
/// <paramref name="HardwareDecode"/> = der Lauf dekodiert per NVDEC. Diagnose eines Hängens: <paramref name="Pauses"/>/<paramref name="Resumes"/>
/// = Signale der Drossel, <paramref name="FragmentAgeSeconds"/> = Sekunden seit dem letzten neuen Fragment (bzw. seit dem Start).
/// </summary>
public sealed record HlsSessionSnapshot(int? ProcessId, bool Running, bool Throttled, int RunStartSegment, string? Encoder, int HighestRequested,
    int Produced, int? ExitCode, double? RunSeconds, bool HardwareDecode = false, int Pauses = 0, int Resumes = 0, double? FragmentAgeSeconds = null);

/// <summary>
/// Remux und Transcode nach HLS-fMP4 (PLAYBACK „Transcoding“, D81, D82, Plan <c>m3-transcode</c>): ein FFmpeg-Prozess je
/// Session nach <c>/transcode/{sessionId:D}/</c>, Segmentgrenzen nach <see cref="HlsPlan"/> (H-5).
/// <list type="bullet">
/// <item>Prozess startet beim ersten Abruf von Init oder Segment, ein Abruf außerhalb des laufenden Bereichs (Seek, auch
/// rückwärts hinter das Fenster) startet an der Grenze dieses Segments neu.</item>
/// <item>Drossel: höchstens <c>Transcode:SegmentsAhead</c> fertige Segmente vor dem Abspielpunkt (höchstes angefragtes
/// Segment, ohne Pause abgeglichen mit <c>PositionTicks</c>), sonst <c>SIGSTOP</c>. Fenster: Segmente, die mehr als
/// <c>Transcode:KeepBehindSeconds</c> vor dem Abspielpunkt enden, werden gelöscht.</item>
/// <item>Platz (<c>Transcode:MaxSizeGb</c>) vor jedem neuen Prozess, sonst <see cref="ISessionRegistry.MarkBlocked"/>.</item>
/// <item>60 s ohne Abruf → Prozess beenden (<see cref="SweepAsync"/>), der nächste Abruf startet neu wie ein Seek.</item>
/// <item><see cref="PlaybackSessionChanged"/> legt nur einen Auftrag in <see cref="Commands"/> (M-3), den
/// <see cref="TranscodeWorker"/> abarbeitet.</item>
/// <item>Scheitert NVDEC beim Start, dekodiert diese Session in Software (Hinweis <c>cuda</c>), scheitert danach der
/// Hardware-Encoder, läuft sie ganz mit Software weiter (Hinweis je Encoder).</item>
/// </list>
/// </summary>
public sealed partial class TranscodeManager(
    SnugshelfSettings settings,
    IDbContextFactory<SnugshelfDbContext> contexts,
    ISessionRegistry sessions,
    ITranscodeCapabilities capabilities,
    FfmpegFeatures features,
    KeyframeIndex keyframes,
    IPartSubtitles partSubtitles,
    ISubtitleCache subtitleCache,
    IAdminNotices notices,
    TranscodeProcessOptions options,
    TimeProvider time,
    ILogger<TranscodeManager> logger) : ITranscodeManager, IHlsStreams
{
    /// <summary>Ein Abruf höchstens so viele Segmente hinter dem laufenden Prozess wartet, weiter vorn startet er neu.</summary>
    public const int SeekGapSegments = 2;

    /// <summary>Fertige Kopie von <c>init.mp4</c>, nur diese wird ausgeliefert.</summary>
    public const string ReadyInitFile = "init.ready.mp4";

    /// <summary>
    /// Subfolder FFmpeg writes into. The monitor moves each finished fragment from there into the session folder, except the
    /// pre-roll fragment (<see cref="HlsCommand.FirstWrittenFragment"/>), which is deleted: it neither gets served nor replaces
    /// a correct file of an earlier run.
    /// </summary>
    public const string RunFolder = "run";

    /// <summary>Segmentnummer von <c>init.mp4</c> in der Warnung bei 503.</summary>
    private const int InitSegment = -1;

    private static readonly TimeSpan GracefulStop = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StartupWait = TimeSpan.FromSeconds(20);

    /// <summary>Scope des Hinweises <see cref="PlaybackNotices.DecoderFallback"/>: Name der Beschleunigung in FFmpeg.</summary>
    public const string HardwareDecodeAccel = "cuda";
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    private readonly ConcurrentDictionary<Guid, SessionState> _sessions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private readonly Channel<TranscodeCommand> _commands = System.Threading.Channels.Channel.CreateUnbounded<TranscodeCommand>(new UnboundedChannelOptions { SingleReader = true });
    private volatile TranscodingSelfTest? _selfTest;
    private int _hardwareNoticeRaised;

    /// <summary>Aufträge für den <see cref="TranscodeWorker"/>.</summary>
    public ChannelReader<TranscodeCommand> Commands => _commands.Reader;

    private string Root => settings.Paths.Transcode;

    // --- Verträge --------------------------------------------------------------------------------------------------

    public ValueTask<bool> HasSpaceAsync(CancellationToken cancellationToken)
    {
        var used = UsedBytes();
        if (MaxBytes() is { } max)
            return ValueTask.FromResult(used < max);
        try
        {
            Directory.CreateDirectory(Root);
            var drive = new DriveInfo(Root);
            return ValueTask.FromResult(used < drive.TotalSize * 0.8 && drive.AvailableFreeSpace > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ValueTask.FromResult(true);
        }
    }

    public IReadOnlyList<int> ProcessIds()
    {
        var ids = new List<int>();
        foreach (var state in _sessions.Values)
        {
            if (state.Run is { HasExited: false } run && ProcessId(run) is { } id)
                ids.Add(id);
        }
        return ids;
    }

    /// <summary>ID des FFmpeg-Prozesses, <c>null</c>, wenn er gerade beendet und entsorgt wurde.</summary>
    private static int? ProcessId(FfmpegRun run)
    {
        try
        {
            return run.Process.Id;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    public string? EncoderOf(Guid sessionId) =>
        _sessions.TryGetValue(sessionId, out var state) && state.Run is { HasExited: false, Encoder: var encoder } && encoder != "copy" ? encoder : null;

    public TranscodingStatus Status()
    {
        var current = capabilities.Current;
        var processes = _sessions.Values.Count(s => s.Run is { HasExited: false });
        return new TranscodingStatus(current.Hardware, current.VideoEncoders, current.HardwareAvailable, processes, UsedBytes(), MaxBytes(), _selfTest);
    }

    public async Task<TranscodingStatus> SelfTestAsync(CancellationToken cancellationToken)
    {
        var current = capabilities.Current;
        var candidates = new List<string>();
        foreach (var family in HardwareKinds.Hardware)
        {
            foreach (var codec in new[] { VideoCodecs.H264, VideoCodecs.Hevc })
            {
                if (HardwareKinds.Encoder(family, codec) is { } name && features.Encoders.Contains(name))
                    candidates.Add(name);
            }
        }
        candidates.Add("libx264");

        var results = new List<EncoderTest>();
        foreach (var encoder in candidates)
            results.Add(await TestEncoderAsync(encoder, cancellationToken).ConfigureAwait(false));
        var suggested = HardwareKinds.Hardware.FirstOrDefault(f => results.Any(r => r.Ok && HardwareKinds.FamilyOf(r.Encoder) == f)) ?? HardwareKinds.None;
        _selfTest = new TranscodingSelfTest(time.GetUtcNow(), suggested, results);
        if (current.Hardware != HardwareKinds.None && !results.Any(r => r.Ok && HardwareKinds.FamilyOf(r.Encoder) == current.Hardware))
        {
            await notices.RaiseAsync(AdminNoticeSeverity.Warning, PlaybackNotices.SelfTestFailed, current.Hardware,
                $"No {current.Hardware} encoder passed the self-test. Suggested Transcode:Hardware: {suggested}.", cancellationToken).ConfigureAwait(false);
        }
        return Status();
    }

    // --- Events ----------------------------------------------------------------------------------------------------

    /// <summary>Handler für <see cref="PlaybackSessionChanged"/> (synchron unter der Sperre des Registers): nur einreihen.</summary>
    public void OnSessionChanged(PlaybackSessionChanged change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Kind is PlaybackSessionChangeKind.Ended or PlaybackSessionChangeKind.Replaced or PlaybackSessionChangeKind.DecisionChanged)
            _commands.Writer.TryWrite(new TranscodeCommand(change.SessionId, change.Kind));
    }

    /// <summary>Ein Auftrag aus <see cref="Commands"/>: Prozess beenden, Ordner löschen.</summary>
    public async Task HandleAsync(TranscodeCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Kind == PlaybackSessionChangeKind.DecisionChanged && _sessions.TryGetValue(command.SessionId, out var state)
            && sessions.Find(command.SessionId) is { } active && StreamRevision.DecisionKey(active.Decision) == state.DecisionKey)
        {
            return;
        }
        await StopSessionAsync(command.SessionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Beendet den Prozess einer Session (SIGTERM, 5 s, dann Kill) und löscht ihren Ordner.</summary>
    public async Task StopSessionAsync(Guid sessionId, CancellationToken cancellationToken)
    {
        var gate = Gate(sessionId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessions.TryRemove(sessionId, out var state) && state.Run is { } run)
                await StopRunAsync(run, graceful: true).ConfigureAwait(false);
            DeleteFolder(Folder(sessionId));
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Shutdown (ARCHITECTURE §9 Schritt 3): alle Prozesse beenden, <c>/transcode</c> leeren.</summary>
    public async Task StopAllAsync(CancellationToken cancellationToken)
    {
        var runs = _sessions.Values.Select(s => s.Run).OfType<FfmpegRun>().ToList();
        _sessions.Clear();
        await Task.WhenAll(runs.Select(r => StopRunAsync(r, graceful: true))).ConfigureAwait(false);
        if (!Directory.Exists(Root))
            return;
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            if (Guid.TryParse(Path.GetFileName(directory), out _))
                DeleteFolder(directory);
        }
    }

    /// <summary>
    /// Einmal je Sekunde (<see cref="TranscodeWorker"/>): Leerlauf (<see cref="TranscodeProcessOptions.IdleTimeout"/> nach
    /// der Uhr des Hosts) beendet den Prozess, Segmente hinter dem Fenster werden gelöscht, Sessions ohne Eintrag im
    /// Register verschwinden.
    /// </summary>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var state in _sessions.Values.ToList())
        {
            if (sessions.Find(state.SessionId) is null)
            {
                await StopSessionAsync(state.SessionId, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (state.Run is { HasExited: false } run && now - state.LastRequestAt >= options.IdleTimeout)
            {
                var gate = Gate(state.SessionId);
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (state.Run == run)
                    {
                        LogIdle(logger, state.SessionId);
                        await StopRunAsync(run, graceful: false).ConfigureAwait(false);
                        state.Run = null;
                    }
                }
                finally
                {
                    gate.Release();
                }
            }
            DeleteBehind(state);
        }
    }

    /// <summary>Zustand einer Session oder <c>null</c> (Tests, Diagnose).</summary>
    public HlsSessionSnapshot? Inspect(Guid sessionId)
    {
        if (!_sessions.TryGetValue(sessionId, out var state))
            return null;
        var run = state.Run;
        var pid = run is null ? null : ProcessId(run);
        return new HlsSessionSnapshot(pid, run is { HasExited: false }, run?.Paused ?? false, run?.StartSegment ?? -1, run?.Encoder, state.HighestRequested,
            run?.Produced ?? -1, run is { HasExited: true } ? run.ExitCode : null, run?.RunSeconds, run?.HardwareDecode ?? false,
            run?.Pauses ?? 0, run?.Resumes ?? 0, run is null ? null : Math.Round(run.FragmentAgeSeconds, 1));
    }

    // --- Auslieferung ----------------------------------------------------------------------------------------------

    public async Task<HlsResponse> GetAsync(HlsSessionInfo session, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Decision.Mode == PlaybackMode.DirectPlay || string.IsNullOrEmpty(path))
            return new HlsResponse.NotFound();
        if (path == "master.m3u8")
            return new HlsResponse.Playlist(MasterPlaylist(session.Decision));

        var state = await StateAsync(session, cancellationToken).ConfigureAwait(false);
        if (state is null)
            return new HlsResponse.NotFound();
        if (path == "main.m3u8")
            return new HlsResponse.Playlist(state.Plan.MediaPlaylist());

        state.LastRequestAt = time.GetUtcNow();
        if (path == HlsCommand.InitFile)
            return await InitAsync(state, cancellationToken).ConfigureAwait(false);
        if (path.EndsWith(".m4s", StringComparison.Ordinal)
            && int.TryParse(path.AsSpan(0, path.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            && index < state.Plan.Segments.Count)
        {
            return await SegmentAsync(state, index, cancellationToken).ConfigureAwait(false);
        }
        return new HlsResponse.NotFound();
    }

    /// <summary>
    /// Das Init-Segment. FFmpeg schreibt <c>init.mp4</c> nicht atomar und bei jedem Neustart neu, ausgeliefert wird deshalb
    /// eine Kopie (<see cref="ReadyInitFile"/>), sobald das erste Fragment eines Laufs fertig ist (davor steht das Init fertig).
    /// </summary>
    private async Task<HlsResponse> InitAsync(SessionState state, CancellationToken cancellationToken)
    {
        var ready = Path.Combine(state.Folder, ReadyInitFile);
        var started = Stopwatch.GetTimestamp();
        var starts = 0;
        while (true)
        {
            if (File.Exists(ready))
                return new HlsResponse.Files([ready]);
            var run = state.Run;
            if (run is not null && (run.Produced >= run.StartFragment || run is { HasExited: true, ExitCode: 0 }))
            {
                CopyInit(state);
                continue;
            }
            if (run is not { HasExited: false })
            {
                if (starts++ >= 2)
                    return Unavailable(state, InitSegment, started, "restarts");
                var target = state.HighestRequested >= 0 ? state.HighestRequested : PositionSegment(state);
                if (await EnsureRunAsync(state, target, cancellationToken).ConfigureAwait(false) is { } failure)
                    return failure;
            }
            if (Stopwatch.GetElapsedTime(started) > options.SegmentTimeout)
                return Unavailable(state, InitSegment, started, "timeout");
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Antwort 503 mit einer Warnung über den Laufzustand (N-5: nur Zahlen und die Session-ID, keine Kommandozeile, keine Pfade),
    /// damit ein vereinzeltes Hängen von FFmpeg sich nachträglich einordnen lässt (Segment <see cref="InitSegment"/> = <c>init.mp4</c>).
    /// </summary>
    private HlsResponse.Unavailable Unavailable(SessionState state, int segment, long started, string reason)
    {
        var run = state.Run;
        LogUnavailable(logger, segment, state.SessionId, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, reason,
            run?.StartSegment ?? -1, run?.Produced ?? -1, run?.Paused ?? false, run?.HasExited ?? false,
            run is { HasExited: true } ? run.ExitCode : null, run is null ? null : Math.Round(run.RunSeconds, 1), Volatile.Read(ref state.HighestRequested),
            run?.Pauses ?? 0, run?.Resumes ?? 0, run is null ? null : Math.Round(run.FragmentAgeSeconds, 1));
        return new HlsResponse.Unavailable();
    }

    private static void CopyInit(SessionState state)
    {
        var temp = Path.Combine(state.Folder, ReadyInitFile + ".tmp");
        File.Copy(Path.Combine(state.Folder, RunFolder, HlsCommand.InitFile), temp, overwrite: true);
        File.Move(temp, Path.Combine(state.Folder, ReadyInitFile), overwrite: true);
    }

    private async Task<HlsResponse> SegmentAsync(SessionState state, int index, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var starts = 0;
        while (true)
        {
            if (Complete(state, index) is { } files)
            {
                Raise(state, index);
                return new HlsResponse.Files(files);
            }
            var run = state.Run;
            if (run is null || !Covers(run, state, index))
            {
                if (starts++ >= 2)
                    return Unavailable(state, index, started, "restarts");
                if (await EnsureRunAsync(state, index, cancellationToken).ConfigureAwait(false) is { } failure)
                    return failure;
            }
            else
            {
                Raise(state, index);
            }
            if (Stopwatch.GetElapsedTime(started) > options.SegmentTimeout)
                return Unavailable(state, index, started, "timeout");
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Raise(SessionState state, int index)
    {
        int current;
        do
        {
            current = state.HighestRequested;
            if (index <= current)
                return;
        }
        while (Interlocked.CompareExchange(ref state.HighestRequested, index, current) != current);
    }

    /// <summary>Der laufende Prozess liefert <paramref name="index"/> bald: ab seinem Start und höchstens knapp vor ihm.</summary>
    private static bool Covers(FfmpegRun run, SessionState state, int index)
    {
        if (run.HasExited)
            return run.ExitCode == 0 && index >= run.StartSegment && index <= CompletedSegment(run, state.Plan);
        return index >= run.StartSegment && index <= CompletedSegment(run, state.Plan) + 1 + SeekGapSegments;
    }

    /// <summary>Startet (oder ersetzt) den Prozess ab Segment <paramref name="index"/>, sofern nicht schon einer passt.</summary>
    private async Task<HlsResponse?> EnsureRunAsync(SessionState state, int index, CancellationToken cancellationToken)
    {
        var gate = Gate(state.SessionId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_sessions.TryGetValue(state.SessionId, out var current) || current != state)
                return new HlsResponse.NotFound();
            if (state.Run is { } existing && Covers(existing, state, index) && !existing.HasExited)
                return null;
            if (state.Run is { } old)
            {
                await StopRunAsync(old, graceful: false).ConfigureAwait(false);
                state.Run = null;
            }
            if (!await HasSpaceAsync(cancellationToken).ConfigureAwait(false))
            {
                sessions.MarkBlocked(state.SessionId, SessionView.BlockedByTranscodeSpace);
                LogNoSpace(logger, state.SessionId);
                return new HlsResponse.NoSpace();
            }
            sessions.MarkBlocked(state.SessionId, null);
            Volatile.Write(ref state.HighestRequested, index);
            Directory.CreateDirectory(state.Folder);

            var encoder = VideoEncoder(state);
            if (encoder != "copy" && HardwareKinds.FamilyOf(encoder) == HardwareKinds.None)
                await NoticeHardwareUnavailableAsync(cancellationToken).ConfigureAwait(false);
            var run = StartRun(state, index, encoder);
            state.Run = run;
            if (run.HardwareDecode && !await StartedAsync(run, cancellationToken).ConfigureAwait(false))
            {
                // Rückfall dieser Session auf Software-Dekodieren (z. B. Treiber ohne NVDEC), der Encoder bleibt.
                LogDecoderFallback(logger, state.SessionId, encoder, LastLine(await run.Errors.ConfigureAwait(false)));
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, PlaybackNotices.DecoderFallback, HardwareDecodeAccel,
                    "Hardware decoding (cuda) failed to start, a session fell back to software decoding.", cancellationToken).ConfigureAwait(false);
                state.SoftwareDecode = true;
                run = StartRun(state, index, encoder);
                state.Run = run;
            }
            if (HardwareKinds.FamilyOf(encoder) != HardwareKinds.None && !await StartedAsync(run, cancellationToken).ConfigureAwait(false))
            {
                // Rückfall dieser Session auf Software (z. B. NVENC-Sitzungslimit), Hinweis je Encoder (dedupliziert).
                LogEncoderFallback(logger, state.SessionId, encoder, LastLine(await run.Errors.ConfigureAwait(false)));
                await notices.RaiseAsync(AdminNoticeSeverity.Warning, PlaybackNotices.EncoderFallback, encoder,
                    $"The hardware encoder {encoder} failed to start, a session fell back to software.", cancellationToken).ConfigureAwait(false);
                state.SoftwareOnly = true;
                state.Run = StartRun(state, index, VideoEncoder(state));
            }
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Wartet, bis der Prozess Ausgabe schreibt oder endet; <c>false</c> = Fehler vor der ersten Ausgabe.</summary>
    private static async Task<bool> StartedAsync(FfmpegRun run, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(started) < StartupWait)
        {
            if (run.Produced >= run.FirstWrittenFragment)
                return true;
            if (run.HasExited)
                return run.ExitCode == 0;
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private FfmpegRun StartRun(SessionState state, int index, string encoder)
    {
        var ffmpeg = FfmpegTools.Ffmpeg ?? throw new InvalidOperationException("ffmpeg not found.");
        var source = state.Source;
        var job = new HlsJob(source.Path, Path.Combine(state.Folder, RunFolder), state.Plan, index, state.Decision, source.VideoIndex, source.AudioIndex, encoder,
            state.Decision.VideoCopy ? null : source.Burn, source.Hdr, source.Height, settings.Transcode.VaapiDevice, features.Filters, options.Threads,
            options.ReadRate, settings.Transcode.SegmentsAhead, source.Concat, state.Decision.VideoCopy ? null : source.FrameSize,
            state.Decision.AudioCopy ? null : source.AudioSampleRate,
            HardwareDecode: !state.SoftwareDecode && capabilities.Current.HardwareDecode && HardwareKinds.FamilyOf(encoder) == HardwareKinds.Nvenc);
        DeleteFolder(job.Folder);
        Directory.CreateDirectory(job.Folder);
        var (process, errors) = FfmpegTools.Start(ffmpeg, HlsCommand.Build(job));
        var run = new FfmpegRun(process, errors, index, state.Plan.Segments[index].FirstFragment, HlsCommand.FirstWrittenFragment(job), encoder,
            job.HardwareDecode);
        run.Monitor = Task.Run(() => MonitorAsync(run, state));
        LogStarted(logger, state.SessionId, index, encoder);
        return run;
    }

    /// <summary>Drossel und Fortschritt eines Prozesses bis zu seinem Ende.</summary>
    private async Task MonitorAsync(FfmpegRun run, SessionState state)
    {
        try
        {
            while (!run.Process.HasExited)
            {
                UpdateProduced(run, state);
                var completed = CompletedSegment(run, state.Plan);
                var allowed = Reference(state) + settings.Transcode.SegmentsAhead;
                if (!run.Stopping)
                {
                    if (completed >= allowed && !run.Paused && ProcessSignals.Pause(run.Process))
                    {
                        run.Paused = true;
                        run.Pauses++;
                    }
                    else if (completed < allowed && run.Paused && ProcessSignals.Resume(run.Process))
                    {
                        run.Paused = false;
                        run.Resumes++;
                    }
                }
                await Task.Delay(Poll).ConfigureAwait(false);
            }
            UpdateProduced(run, state);
            var errors = await run.Errors.ConfigureAwait(false);
            run.ExitCode = run.Process.ExitCode;
            run.HasExited = true;
            if (run.ExitCode != 0 && !run.Stopping)
                LogFailed(logger, state.SessionId, run.ExitCode, LastLine(errors));
        }
#pragma warning disable CA1031 // Der Wächter darf den Prozess nicht mitreißen, Fehler stehen im Log.
        catch (Exception e)
#pragma warning restore CA1031
        {
            run.HasExited = true;
            LogMonitorFailed(logger, e, state.SessionId);
        }
    }

    /// <summary>Moves the run's finished fragments into the session folder, the pre-roll fragment is deleted instead.</summary>
    private static void UpdateProduced(FfmpegRun run, SessionState state)
    {
        var before = run.Produced;
        while (run.Produced + 1 < state.Plan.FragmentCount)
        {
            var fragment = run.Produced + 1;
            var name = HlsCommand.FragmentFile(fragment);
            var written = Path.Combine(state.Folder, RunFolder, name);
            if (!File.Exists(written))
                break;
            try
            {
                if (fragment < run.StartFragment)
                    File.Delete(written);
                else
                    File.Move(written, Path.Combine(state.Folder, name), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                break;
            }
            run.Produced = fragment;
        }
        if (run.Produced != before)
            run.FragmentProduced();
    }

    /// <summary>Letztes vollständiges Segment des Laufs (−1 = noch keins).</summary>
    private static int CompletedSegment(FfmpegRun run, HlsPlan plan)
    {
        if (run.Produced < run.StartFragment)
            return run.StartSegment - 1;
        if (run.Produced + 1 >= plan.FragmentCount)
            return plan.Segments.Count - 1;
        return plan.SegmentOfFragment(run.Produced + 1) - 1;
    }

    /// <summary>Abspielpunkt: höchstes angefragtes Segment, ohne Pause mindestens die gemeldete Position (N-6).</summary>
    private int Reference(SessionState state)
    {
        var reference = Math.Max(state.HighestRequested, state.Run?.StartSegment ?? 0);
        if (sessions.Find(state.SessionId) is { PausedSince: null, PositionTicks: > 0 } active)
            reference = Math.Max(reference, state.Plan.SegmentAt(TimeSpan.FromTicks(active.PositionTicks).TotalSeconds));
        return reference;
    }

    private int PositionSegment(SessionState state) =>
        sessions.Find(state.SessionId) is { PositionTicks: > 0 } active ? state.Plan.SegmentAt(TimeSpan.FromTicks(active.PositionTicks).TotalSeconds) : 0;

    private static IReadOnlyList<string>? Complete(SessionState state, int index)
    {
        var segment = state.Plan.Segments[index];
        var files = new List<string>(segment.LastFragment - segment.FirstFragment + 1);
        for (var fragment = segment.FirstFragment; fragment <= segment.LastFragment; fragment++)
        {
            var file = Path.Combine(state.Folder, HlsCommand.FragmentFile(fragment));
            if (!File.Exists(file))
                return null;
            files.Add(file);
        }
        return files;
    }

    private void DeleteBehind(SessionState state)
    {
        if (!Directory.Exists(state.Folder))
            return;
        var reference = Reference(state);
        var cutoff = state.Plan.Segments[Math.Min(reference, state.Plan.Segments.Count - 1)].Start - settings.Transcode.KeepBehindSeconds;
        foreach (var file in Directory.EnumerateFiles(state.Folder, "f*.m4s"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!int.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var fragment) || fragment >= state.Plan.FragmentCount)
                continue;
            var segment = state.Plan.Segments[state.Plan.SegmentOfFragment(fragment)];
            if (segment.Start + segment.Duration <= cutoff)
                TryDelete(file);
        }
    }

    private string VideoEncoder(SessionState state)
    {
        var decision = state.Decision;
        if (decision.VideoCopy || state.Source.VideoIndex is null)
            return "copy";
        var codec = decision.VideoCodec ?? VideoCodecs.H264;
        var current = capabilities.Current;
        if (!state.SoftwareOnly && current.HardwareAvailable && HardwareKinds.Encoder(current.Hardware, codec) is { } hardware
            && current.VideoEncoders.Contains(hardware))
            return hardware;
        return HardwareKinds.Encoder(HardwareKinds.None, codec) is { } software && features.Encoders.Contains(software) ? software : "libx264";
    }

    private async Task NoticeHardwareUnavailableAsync(CancellationToken cancellationToken)
    {
        var current = capabilities.Current;
        if (current.Hardware == HardwareKinds.None || current.HardwareAvailable || Interlocked.Exchange(ref _hardwareNoticeRaised, 1) == 1)
            return;
        await notices.RaiseAsync(AdminNoticeSeverity.Warning, PlaybackNotices.HardwareUnavailable, current.Hardware,
            $"Transcode:Hardware is {current.Hardware}, but no usable device or encoder was found. Transcoding uses software.", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<EncoderTest> TestEncoderAsync(string encoder, CancellationToken cancellationToken)
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return new EncoderTest(encoder, false, "ffmpeg not found");
        var family = HardwareKinds.FamilyOf(encoder);
        var device = settings.Transcode.VaapiDevice;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error" };
        if (family == HardwareKinds.Vaapi)
            args.AddRange(["-vaapi_device", device]);
        else if (family == HardwareKinds.Qsv)
            args.AddRange(["-init_hw_device", $"vaapi=va:{device}", "-init_hw_device", "qsv=qs@va", "-filter_hw_device", "qs"]);
        args.AddRange(["-f", "lavfi", "-i", "testsrc2=size=320x240:rate=25:duration=1"]);
        var filter = family switch
        {
            HardwareKinds.Vaapi => "format=nv12,hwupload",
            HardwareKinds.Qsv => "format=nv12,hwupload=extra_hw_frames=64",
            _ => "format=yuv420p",
        };
        args.AddRange(["-vf", filter, "-frames:v", "10", "-c:v", encoder, "-f", "null", "-"]);
        var result = await FfmpegTools.RunAsync(ffmpeg, args, TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0 ? new EncoderTest(encoder, true) : new EncoderTest(encoder, false, result.TimedOut ? "timeout" : CleanError(result.Errors));
    }

    // --- Zustand -----------------------------------------------------------------------------------------------------

    private async Task<SessionState?> StateAsync(HlsSessionInfo session, CancellationToken cancellationToken)
    {
        var key = StreamRevision.DecisionKey(session.Decision);
        if (_sessions.TryGetValue(session.SessionId, out var existing) && existing.DecisionKey == key && existing.MediaVersionId == session.MediaVersionId)
            return existing;

        var gate = Gate(session.SessionId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(session.SessionId, out existing))
            {
                if (existing.DecisionKey == key && existing.MediaVersionId == session.MediaVersionId)
                    return existing;
                _sessions.TryRemove(session.SessionId, out _);
                if (existing.Run is { } run)
                    await StopRunAsync(run, graceful: false).ConfigureAwait(false);
                DeleteFolder(existing.Folder);
            }
            if (await SourceAsync(session, cancellationToken).ConfigureAwait(false) is not { } source)
                return null;
            HlsPlan plan;
            if (source.Parts is { Count: > 1 } parts)
            {
                (plan, source) = await PartsPlanAsync(session, source, parts, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                plan = session.Decision.VideoCopy && source.VideoIndex is { } video
                    ? HlsPlan.ForCopy(await keyframes.GetAsync(source.FileId, source.Path, source.MTime, video, cancellationToken).ConfigureAwait(false))
                    : await TranscodePlanAsync(source, cancellationToken).ConfigureAwait(false);
            }
            var state = new SessionState(session.SessionId, session.MediaVersionId, key, session.Decision, source, plan, Folder(session.SessionId))
            {
                LastRequestAt = time.GetUtcNow(),
            };
            _sessions[session.SessionId] = state;
            return state;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Mehrteilige Version (D88): Keyframes bzw. Längen je Teil auf der Zeitachse des Concat-Demuxers
    /// (<see cref="KeyframeList.Concat"/>), dazu die Liste <see cref="ConcatList.FileName"/> im Ordner der Session mit
    /// denselben Längen. Die Quelle zeigt danach auf die Liste.
    /// </summary>
    private async Task<(HlsPlan Plan, SourceInfo Source)> PartsPlanAsync(HlsSessionInfo session, SourceInfo source, IReadOnlyList<SourcePart> parts,
        CancellationToken cancellationToken)
    {
        var lists = new List<KeyframeList>(parts.Count);
        foreach (var part in parts)
        {
            if (session.Decision.VideoCopy && source.VideoIndex is { } video)
            {
                lists.Add(await keyframes.GetAsync(part.FileId, part.Path, part.MTime, video, cancellationToken).ConfigureAwait(false));
            }
            else
            {
                var (start, duration) = await KeyframeIndex.ProbeFormatAsync(part.Path, cancellationToken).ConfigureAwait(false);
                lists.Add(new KeyframeList(start, duration, []));
            }
        }
        var timeline = KeyframeList.Concat(lists);
        var plan = session.Decision.VideoCopy && source.VideoIndex is not null
            ? HlsPlan.ForCopy(timeline)
            : HlsPlan.ForTranscode(0, timeline.Duration);
        var folder = Folder(session.SessionId);
        Directory.CreateDirectory(folder);
        var list = Path.Combine(folder, ConcatList.FileName);
        await File.WriteAllTextAsync(list, ConcatList.Build([.. parts.Select((p, i) => (p.Path, lists[i].Duration))]), cancellationToken)
            .ConfigureAwait(false);
        var burn = source.Burn;
        if (source.BurnParts is { } subtitles && subtitles.Count == parts.Count && burn is { Image: true })
        {
            // Externe Bild-Untertitel aller Teile (D88 Nachzug): dieselben Längen, damit Teil k ab derselben Zeit beginnt,
            // inpoint = Startzeit des Video-Teils, damit die Zeiten der Untertitel-Datei relativ zu ihm bleiben. Nicht bei einer
            // .idx (D88 Nachzug 2): Sie beginnt bei 0, ein inpoint vor dem ersten Untertitel bricht das Öffnen ab.
            var subtitleList = Path.Combine(folder, ConcatList.SubtitleFileName);
            var subtitleText = ConcatList.Build([.. subtitles.Select((p, i) => (p, lists[i].Duration))],
                [.. lists.Select((l, i) => IsVobSubIndex(subtitles[i]) ? (double?)null : l.StartTime)]);
            await File.WriteAllTextAsync(subtitleList, subtitleText, cancellationToken).ConfigureAwait(false);
            burn = burn with { ExternalPath = subtitleList, Concat = true };
        }
        return (plan, source with { Path = list, Concat = true, Burn = burn });
    }

    private static bool IsVobSubIndex(string path) => Path.GetExtension(path).Equals(".idx", StringComparison.OrdinalIgnoreCase);

    private static async Task<HlsPlan> TranscodePlanAsync(SourceInfo source, CancellationToken cancellationToken)
    {
        var (start, duration) = await KeyframeIndex.ProbeFormatAsync(source.Path, cancellationToken).ConfigureAwait(false);
        if (duration <= 0 && source.Runtime is { } runtime)
            duration = runtime.TotalSeconds;
        return HlsPlan.ForTranscode(start, duration);
    }

    private async Task<SourceInfo?> SourceAsync(HlsSessionInfo session, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var version = await db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .SingleOrDefaultAsync(v => v.Id == session.MediaVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null)
            return null;
        var decision = session.Decision;
        var multiPart = MediaParts.IsMultiPart(version);
        if (multiPart && (MediaParts.Problem(version) is not null || version.Files.Any(f => !File.Exists(f.Path))))
            return null;
        var files = version.Files.Where(f => f.MissingSince is null).ToList();
        var file = multiPart ? MediaParts.Primary(version)
            : files.FirstOrDefault(f => f.Streams.Any(s => s.Id == decision.VideoStreamId)) ?? files.FirstOrDefault();
        if (file is null || !File.Exists(file.Path))
            return null;
        var streams = file.Streams;
        var video = streams.FirstOrDefault(s => s.Id == decision.VideoStreamId && s.Type == MediaStreamType.Video)
            ?? streams.Where(s => s.Type == MediaStreamType.Video && s.ExternalPath is null).MinBy(s => s.Index);
        var audio = streams.FirstOrDefault(s => s.Id == decision.AudioStreamId && s.Type == MediaStreamType.Audio && s.ExternalPath is null);
        BurnSubtitle? burn = null;
        IReadOnlyList<string>? burnParts = null;
        if (decision.Burn && streams.FirstOrDefault(s => s.Id == decision.SubtitleStreamId && s.Type == MediaStreamType.Subtitle) is { } subtitle)
        {
            var image = SubtitleFormats.IsImage(MediaCodecNames.FromProbe(MediaStreamType.Subtitle, subtitle.Codec));
            var index = subtitle.ExternalPath is not null ? subtitle.ExternalStreamIndex ?? 0
                : image ? subtitle.Index
                : streams.Count(s => s.Type == MediaStreamType.Subtitle && s.ExternalPath is null && s.Index < subtitle.Index);
            burn = new BurnSubtitle(image, subtitle.ExternalPath, index);
            // Teile (D88): Text über die zusammengeführte WebVTT-Datei (libass liest keine ffconcat-Liste), Bild eingebettet
            // läuft über den Concat-Demuxer mit. Extern als Bild: eine zweite ffconcat-Liste, wenn jeder Teil ein Gegenstück
            // hat (D88 Nachzug), sonst nur Teil 1.
            if (multiPart && !image)
            {
                var merged = await partSubtitles.GetAsync(subtitle.Id, PartSubtitles.PartsOf(version, subtitle), cancellationToken).ConfigureAwait(false);
                burn = merged.Path is { } vtt ? new BurnSubtitle(false, vtt, 0) : null;
            }
            else if (!image && subtitle.ExternalPath is { } textPath && SubtitleCodecs.ForcedDemuxer(subtitle.Codec) is not null)
            {
                // MicroDVD/SubViewer (D89): libass erkennt sie nicht sicher und kennt keine Bildrate, deshalb über die WebVTT-Datei.
                var converted = await subtitleCache.GetAsync(SubtitleSource.Of(subtitle, textPath, video), cancellationToken).ConfigureAwait(false);
                burn = converted.Path is { } vtt ? new BurnSubtitle(false, vtt, 0) : null;
            }
            else if (multiPart && subtitle.ExternalPath is not null)
            {
                // Der Concat-Demuxer ordnet Spuren nach Index zu: Das Gegenstück muss in seiner Datei an derselben Stelle stehen.
                var counterparts = MediaParts.Ordered(version).Select(p => MediaParts.Counterpart(subtitle, p)).ToList();
                if (counterparts.All(c => c is { ExternalPath: { } path } && File.Exists(path) && c.ExternalStreamIndex == subtitle.ExternalStreamIndex))
                    burnParts = [.. counterparts.Select(c => c!.ExternalPath!)];
            }
        }
        var hdr = !string.IsNullOrEmpty(version.VideoRange) && !string.Equals(version.VideoRange, VideoRanges.Sdr, StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<SourcePart>? parts = multiPart ? [.. MediaParts.Ordered(version).Select(p => new SourcePart(p.Id, p.Path, p.MTime))] : null;
        (int, int)? frame = null;
        if (video is not null && MediaParts.VideoDiffers(version))
            frame = MediaParts.FrameSize(version, video.Index) ?? (version is { Width: > 0 and var w, Height: > 0 and var h } ? (w, h) : null);
        // Audio der Teile abweichend (D88 Nachzug 2): feste Abtastrate von Teil 1, unbekannt 48 kHz (-ac kommt aus der Entscheidung).
        int? sampleRate = audio is not null && MediaParts.AudioDiffers(version, audio) ? audio.SampleRate is > 0 and var rate ? rate : 48_000 : null;
        return new SourceInfo(file.Id, file.Path, file.MTime, video?.Index, audio?.Index, burn, hdr, version.Height, version.Runtime)
        {
            Parts = parts,
            BurnParts = burnParts,
            FrameSize = frame,
            AudioSampleRate = sampleRate,
        };
    }

    private static string MasterPlaylist(PlaybackDecision decision)
    {
        var bandwidth = decision.MaxBitrate is > 0 and var bitrate ? bitrate : 8_000_000;
        return new StringBuilder()
            .Append("#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-INDEPENDENT-SEGMENTS\n")
            .Append(CultureInfo.InvariantCulture, $"#EXT-X-STREAM-INF:BANDWIDTH={bandwidth}\n")
            .Append("main.m3u8\n")
            .ToString();
    }

    private string Folder(Guid sessionId) => Path.Combine(Root, sessionId.ToString("D"));

    private SemaphoreSlim Gate(Guid sessionId) => _gates.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));

    private long UsedBytes()
    {
        if (!Directory.Exists(Root))
            return 0;
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(Root).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                try
                {
                    total += file.Length;
                }
                catch (FileNotFoundException)
                {
                    // Gerade gelöscht.
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Ordner gerade weg.
        }
        return total;
    }

    private long? MaxBytes() => settings.Transcode.MaxSizeGb is > 0 and var gb ? (long)(gb * 1024 * 1024 * 1024) : null;

    private static async Task StopRunAsync(FfmpegRun run, bool graceful)
    {
        run.Stopping = true;
        if (run.Process.HasExited)
        {
            await WaitMonitorAsync(run).ConfigureAwait(false);
            return;
        }
        if (graceful && ProcessSignals.Terminate(run.Process))
        {
            using var timeout = new CancellationTokenSource(GracefulStop);
            try
            {
                await run.Process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Nach 5 s hart beenden.
            }
        }
        FfmpegTools.Kill(run.Process);
        await WaitMonitorAsync(run).ConfigureAwait(false);
    }

    private static async Task WaitMonitorAsync(FfmpegRun run)
    {
        if (run.Monitor is { } monitor)
            await monitor.ConfigureAwait(false);
        run.Process.Dispose();
    }

    private static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 3 && Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // FFmpeg schrieb gerade noch, erneut versuchen.
                Thread.Sleep(50);
            }
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Beim nächsten Durchlauf.
        }
    }

    private static string LastLine(string errors) =>
        CleanError(errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty);

    /// <summary>Erste Zeile einer FFmpeg-Meldung ohne Pfade (Selbsttest, Logs).</summary>
    public static string CleanError(string errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var line = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty;
        var words = line.Split(' ').Select(w => w.Contains('/', StringComparison.Ordinal) ? "<path>" : w);
        var clean = string.Join(' ', words);
        return clean.Length > 300 ? clean[..300] : clean;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "FFmpeg started for session {SessionId} at segment {Segment} ({Encoder})")]
    private static partial void LogStarted(ILogger logger, Guid sessionId, int segment, string encoder);

    [LoggerMessage(Level = LogLevel.Warning, Message = "FFmpeg for session {SessionId} exited with code {ExitCode}: {Error}")]
    private static partial void LogFailed(ILogger logger, Guid sessionId, int exitCode, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hardware decoding failed for session {SessionId} ({Encoder}), falling back to software decoding: {Error}")]
    private static partial void LogDecoderFallback(ILogger logger, Guid sessionId, string encoder, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hardware encoder {Encoder} failed for session {SessionId}, falling back to software: {Error}")]
    private static partial void LogEncoderFallback(ILogger logger, Guid sessionId, string encoder, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Segment {Segment} for session {SessionId} unavailable after {WaitMs} ms ({Reason}): "
        + "run from segment {RunStartSegment}, produced fragment {Produced}, paused {Paused}, exited {HasExited} (code {ExitCode}), "
        + "process age {RunSeconds} s, highest requested {HighestRequested}, pauses {Pauses}, resumes {Resumes}, "
        + "last fragment {FragmentAgeSeconds} s ago")]
    private static partial void LogUnavailable(ILogger logger, int segment, Guid sessionId, long waitMs, string reason, int runStartSegment, int produced,
        bool paused, bool hasExited, int? exitCode, double? runSeconds, int highestRequested, int pauses, int resumes, double? fragmentAgeSeconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "No transcode space for session {SessionId}")]
    private static partial void LogNoSpace(ILogger logger, Guid sessionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "FFmpeg for session {SessionId} stopped after idle time")]
    private static partial void LogIdle(ILogger logger, Guid sessionId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Transcode monitor failed for session {SessionId}")]
    private static partial void LogMonitorFailed(ILogger logger, Exception exception, Guid sessionId);

    private sealed record SourceInfo(Guid FileId, string Path, DateTimeOffset MTime, int? VideoIndex, int? AudioIndex, BurnSubtitle? Burn, bool Hdr,
        int? Height, TimeSpan? Runtime)
    {
        /// <summary>Teile einer mehrteiligen Version in Abspielreihenfolge (D88), sonst <c>null</c>.</summary>
        public IReadOnlyList<SourcePart>? Parts { get; init; }

        /// <summary><see cref="Path"/> ist die ffconcat-Liste der Teile.</summary>
        public bool Concat { get; init; }

        /// <summary>
        /// Externes Bild-Untertitel je Teil in Abspielreihenfolge (D88 Nachzug), nur wenn jeder Teil ein Gegenstück hat.
        /// <see cref="PartsPlanAsync"/> macht daraus eine zweite ffconcat-Liste.
        /// </summary>
        public IReadOnlyList<string>? BurnParts { get; init; }

        /// <summary>Feste Ausgabegröße, wenn das Video der Teile abweicht (<see cref="MediaParts.VideoDiffers"/>).</summary>
        public (int Width, int Height)? FrameSize { get; init; }

        /// <summary>Feste Abtastrate beim Neukodieren, wenn das Audio der Teile abweicht (<see cref="MediaParts.AudioDiffers"/>).</summary>
        public int? AudioSampleRate { get; init; }
    }

    private sealed record SourcePart(Guid FileId, string Path, DateTimeOffset MTime);

    private sealed class SessionState(Guid sessionId, Guid mediaVersionId, string decisionKey, PlaybackDecision decision, SourceInfo source, HlsPlan plan, string folder)
    {
        public int HighestRequested = -1;

        public Guid SessionId { get; } = sessionId;

        public Guid MediaVersionId { get; } = mediaVersionId;

        public string DecisionKey { get; } = decisionKey;

        public PlaybackDecision Decision { get; } = decision;

        public SourceInfo Source { get; } = source;

        public HlsPlan Plan { get; } = plan;

        public string Folder { get; } = folder;

        public FfmpegRun? Run { get; set; }

        public DateTimeOffset LastRequestAt { get; set; }

        public bool SoftwareOnly { get; set; }

        /// <summary>NVDEC ist für diese Session gescheitert, sie dekodiert in Software.</summary>
        public bool SoftwareDecode { get; set; }
    }

    private sealed class FfmpegRun(Process process, Task<string> errors, int startSegment, int startFragment, int firstWrittenFragment, string encoder,
        bool hardwareDecode)
    {
        public bool HardwareDecode { get; } = hardwareDecode;

        public Process Process { get; } = process;

        public Task<string> Errors { get; } = errors;

        public int StartSegment { get; } = startSegment;

        /// <summary>First fragment the run serves; fragments from <see cref="FirstWrittenFragment"/> up to it are pre-roll.</summary>
        public int StartFragment { get; } = startFragment;

        public int FirstWrittenFragment { get; } = firstWrittenFragment;

        public string Encoder { get; } = encoder;

        private readonly long _startedAt = Stopwatch.GetTimestamp();

        /// <summary>Sekunden seit dem Start des Prozesses (Diagnose).</summary>
        public double RunSeconds => Stopwatch.GetElapsedTime(_startedAt).TotalSeconds;

        public Task? Monitor { get; set; }

        public int Produced { get; set; } = firstWrittenFragment - 1;

        private long _lastFragmentAt = Stopwatch.GetTimestamp();

        /// <summary>Sekunden seit dem letzten neuen Fragment, ohne eins seit dem Start (Diagnose).</summary>
        public double FragmentAgeSeconds => Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastFragmentAt)).TotalSeconds;

        public void FragmentProduced() => Interlocked.Exchange(ref _lastFragmentAt, Stopwatch.GetTimestamp());

        /// <summary>Gesendete <c>SIGSTOP</c>/<c>SIGCONT</c> der Drossel (nur der Wächter schreibt).</summary>
        public int Pauses { get; set; }

        public int Resumes { get; set; }

        public volatile bool Paused;

        public volatile bool Stopping;

        public volatile bool HasExited;

        public int ExitCode { get; set; }
    }
}

/// <summary>Ein Auftrag aus <see cref="PlaybackSessionChanged"/> an den <see cref="TranscodeWorker"/>.</summary>
public sealed record TranscodeCommand(Guid SessionId, PlaybackSessionChangeKind Kind);
