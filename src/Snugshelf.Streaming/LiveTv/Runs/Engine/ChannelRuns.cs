using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Playback;
using Snugshelf.Streaming.Ffmpeg;
using Snugshelf.Streaming.LiveTv.Schedule.Api;
using Snugshelf.Streaming.Sessions;
using Snugshelf.Streaming.Transcoding;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>A run in <see cref="ChannelRuns.Inspect"/>; <see cref="PeakProcesses"/> = most program processes it ever ran at once.</summary>
public sealed record LiveRunSnapshot(
    string Key,
    Guid ChannelId,
    string? Profile,
    Guid? ShiftViewerId,
    LiveRunState State,
    IReadOnlyList<Guid> CountingViewers,
    IReadOnlyList<int> LiveProcessIds,
    IReadOnlyList<long> ProgramsStarted,
    long Discontinuities,
    IReadOnlyList<long> ReadyCells,
    int PeakProcesses,
    string Folder);

/// <summary>
/// Snapshot for tests: every run and timeshift stream, the live FFmpeg process ids, every process id ever started and the
/// most FFmpeg processes that ever ran at once over all runs.
/// </summary>
public sealed record LiveRunsSnapshot(IReadOnlyList<LiveRunSnapshot> Runs, IReadOnlyList<int> LiveProcessIds, IReadOnlyList<int> StartedProcessIds,
    int PeakProcesses);

/// <summary>
/// The live HLS runtime (work package Scope 3, plan D-9, D-11, D-13, D-14): one <see cref="ChannelRun"/> per run key
/// <c>live:{channelId:N}:{profile}</c>, started by the first join, shared by every viewer of the key, and the viewers'
/// timeshift streams.
/// <list type="bullet">
/// <item>Start: free space, <c>LiveTv:MaxActiveChannels</c> over running runs and the run slot, all under one lock, else
/// 429 <c>livetv.capacity</c>. A failed run holds neither.</item>
/// <item>Schedule clock (<see cref="TimeProvider"/>): the first process starts at the cell before now, the next program's
/// process once now + <c>AheadSeconds</c> reaches its start - <c>LeadSeconds</c>, never more than two per run; the
/// window ends at the cell of now + <c>AheadSeconds</c>. Waits for FFmpeg output use the real clock, bounded.</item>
/// <item>Viewers count while active within <c>IdleSeconds</c>, with an open session in mode <c>Live</c> or joining; a run
/// without counting viewers stops <c>IdleSeconds</c> later.</item>
/// <item>Failures: a crash restarts the program once at its first incomplete cell, a second one fails the run (503 until
/// it expires or a new play replaces it); a hardware encoder failing before its first fragment switches the run to
/// software.</item>
/// </list>
/// </summary>
public sealed partial class ChannelRuns(
    SnugshelfSettings settings,
    ChannelRunSources sources,
    LiveSessions sessions,
    LiveChannelAccess access,
    ChannelLogoFiles logos,
    ISessionTransitions transitions,
    ISessionRegistry registry,
    ITranscodeSpace space,
    ITranscodeCapabilities capabilities,
    FfmpegFeatures features,
    TranscodeProcessOptions processOptions,
    LiveRunOptions options,
    IDbContextFactory<SnugshelfDbContext> contexts,
    TimeProvider time,
    ILogger<ChannelRuns> logger) : IChannelRuns, ILiveStreams
{
    public const string LiveFolder = "live";

    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan BehindWarningEvery = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, ChannelRun> _runs = new(StringComparer.Ordinal);
    private readonly ShiftStreams _shifts = new();
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _activity = new();
    private readonly ConcurrentQueue<int> _started = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lazy<Task<string>> _ffmpegVersion = new(FfmpegVersionAsync);
    private int _peak;

    private LiveTvSettings Live => settings.LiveTv;

    private TimeSpan Idle => TimeSpan.FromSeconds(Live.IdleSeconds);

    /// <summary>Root of every live folder: <c>{Paths:Transcode}/live</c>.</summary>
    public string Root => Path.Combine(settings.Paths.Transcode, LiveFolder);

    public static string RunKey(Guid channelId, string profile) => string.Create(CultureInfo.InvariantCulture, $"live:{channelId:N}:{profile}");

    // --- IChannelRuns -------------------------------------------------------------------------------------------------

    public async Task<LiveTvResult<ChannelRunInfo>> StartAsync(Guid channelId, string profileKey, CancellationToken cancellationToken)
    {
        var started = await EnsureAsync(channelId, profileKey, null, cancellationToken).ConfigureAwait(false);
        return started.Value is { } run ? LiveTvResult<ChannelRunInfo>.Ok(Info(run)) : Fail<ChannelRunInfo>(started);
    }

    public async Task StopAsync(Guid channelId, string profileKey, CancellationToken cancellationToken)
    {
        if (_runs.TryRemove(RunKey(channelId, profileKey), out var run))
            await StopRunAsync(run).ConfigureAwait(false);
    }

    public async Task<LiveTvResult<ChannelRunInfo>> JoinAsync(Guid channelId, string profileKey, Guid viewerId, CancellationToken cancellationToken)
    {
        var started = await EnsureAsync(channelId, profileKey, viewerId, cancellationToken).ConfigureAwait(false);
        return started.Value is { } run ? LiveTvResult<ChannelRunInfo>.Ok(Info(run)) : Fail<ChannelRunInfo>(started);
    }

    public void Leave(Guid channelId, string profileKey, Guid viewerId)
    {
        if (!_runs.TryGetValue(RunKey(channelId, profileKey), out var run))
            return;
        lock (run.Viewers)
        {
            if (run.Viewers.Remove(viewerId) && run.Viewers.Count == 0)
                run.IdleSince = time.GetUtcNow();
        }
    }

    // --- ILiveStreams -------------------------------------------------------------------------------------------------

    public LiveRunState RunState(Guid channelId, string profile) =>
        _runs.TryGetValue(RunKey(channelId, profile), out var run) ? run.State : LiveRunState.None;

    public void Touch(Guid viewerId) => _activity[viewerId] = time.GetUtcNow();

    public async Task<LiveStreamAnswer> PlaylistAsync(LiveStreamKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Find(key) is not { } run)
            return NotFound();
        if (Refused(run) is { } refused)
            return refused;
        await run.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!run.Stopped)
            {
                await AdvanceAsync(run).ConfigureAwait(false);
                await ScheduleAsync(run, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            run.Gate.Release();
        }
        var deadline = Deadline();
        while (true)
        {
            var text = await UnderGateAsync(run, async () =>
            {
                await AdvanceAsync(run).ConfigureAwait(false);
                if (!run.Filled && !run.Stopped)
                    await ScheduleAsync(run, cancellationToken).ConfigureAwait(false);
                var channelNow = run.ChannelTime(time.GetUtcNow());
                var window = run.Window(channelNow, Live);
                if (window.Segments.Count == 0)
                    return null;
                run.Filled |= window.Segments[^1].Sequence >= run.Grid.CellOf(channelNow.AddSeconds(Live.AheadSeconds)) - 1;
                return run.PlaylistText(window);
            }, cancellationToken).ConfigureAwait(false);
            if (Refused(run) is { } failed)
                return failed;
            var expired = TimeProvider.System.GetUtcNow() >= deadline;
            // A first window short of the cell before now + AheadSeconds starts the player on a few seconds of buffer (stall);
            // that cell is always producible, the next program's process has started once now + AheadSeconds passes it.
            if (text is not null && (run.Filled || expired))
                return new LiveStreamAnswer(200, Playlist: text);
            if (expired)
                return Unavailable();
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<LiveStreamAnswer> InitAsync(LiveStreamKey key, string initHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Find(key) is not { } run)
            return NotFound();
        if (Refused(run) is { } refused)
            return refused;
        var file = await UnderGateAsync(run, async () =>
        {
            await AdvanceAsync(run).ConfigureAwait(false);
            return run.InitFile(initHash);
        }, cancellationToken).ConfigureAwait(false);
        return file is null ? NotFound() : new LiveStreamAnswer(200, Files: [file]);
    }

    public async Task<LiveStreamAnswer> SegmentAsync(LiveStreamKey key, long sequence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (Find(key) is not { } run)
            return NotFound();
        var deadline = Deadline();
        while (true)
        {
            if (Refused(run) is { } refused)
                return refused;
            var (answer, wait) = await UnderGateAsync(run, () => SegmentNowAsync(run, sequence), cancellationToken).ConfigureAwait(false);
            if (answer is not null)
                return answer;
            if (!wait || run.Stopped || TimeProvider.System.GetUtcNow() >= deadline)
                return wait && !run.Stopped ? Unavailable() : NotFound();
            await Task.Delay(Poll, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<LiveTvResult<LiveShiftStarted>> StartShiftAsync(Guid channelId, Guid viewerId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var viewer = await sessions.FindAsync(viewerId, cancellationToken).ConfigureAwait(false);
        var profile = Live.Profiles.FirstOrDefault(p => string.Equals(p.Key, viewer?.Profile, StringComparison.Ordinal)) ?? Live.Profiles.FirstOrDefault();
        if (profile is null || await sources.ChannelAsync(channelId, cancellationToken).ConfigureAwait(false) is not { } channel)
            return LiveTvResult<LiveShiftStarted>.Fail(404, LiveTvErrors.ChannelNotFound, "Channel not found.");
        if (!await space.HasSpaceAsync(cancellationToken).ConfigureAwait(false))
            return LiveTvResult<LiveShiftStarted>.Fail(429, LiveTvErrors.Capacity, "No space for a timeshift stream.",
                ProblemText.Of("problems.livetv.capacity.timeshift"));
        var rev = ShiftRevision.Of(viewerId, at);
        var folder = Path.Combine(Root, "shift", viewerId.ToString("N"), rev);
        var run = new ChannelRun($"shift:{viewerId:N}:{rev}", channel, profile.Key, profile, new SegmentGrid(at, Live.SegmentSeconds), folder,
            time.GetUtcNow(), viewerId, rev, at);
        if (_shifts.Replace(viewerId, run) is { } old)
            await StopRunAsync(old).ConfigureAwait(false);
        await run.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(run.ProcessFolder);
            await ScheduleAsync(run, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            run.Gate.Release();
        }
        if (run.PlannedUntil is null || run.State != LiveRunState.Running)
        {
            if (_shifts.Remove(run))
                await StopRunAsync(run).ConfigureAwait(false);
            return LiveTvResult<LiveShiftStarted>.Fail(404, LiveStreamCodes.NotFound, "No program to play at this time.",
                ProblemText.Of("problems.request.not_found.livetv_no_program"));
        }
        return LiveTvResult<LiveShiftStarted>.Ok(new LiveShiftStarted(rev, at));
    }

    public async Task StopShiftAsync(Guid viewerId, CancellationToken cancellationToken)
    {
        if (_shifts.Remove(viewerId) is { } run)
            await StopRunAsync(run).ConfigureAwait(false);
        if (options.AfterShiftStop is { } hook)
            await hook().ConfigureAwait(false);
    }

    // --- Sweep, events, shutdown --------------------------------------------------------------------------------------

    /// <summary>
    /// One round of <see cref="LiveRunSweeper"/> (also called by tests after moving the clock): viewers that stopped
    /// counting leave, idle runs, expired failed markers and idle timeshift streams stop, a run whose channel is gone stops,
    /// and every other run starts its due program processes and collects output.
    /// </summary>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        foreach (var run in _runs.Values.ToList())
        {
            if (run.State == LiveRunState.Failed)
            {
                if (now - run.LastRequestAt >= Idle && _runs.TryRemove(new KeyValuePair<string, ChannelRun>(run.Key, run)))
                    await StopRunAsync(run).ConfigureAwait(false);
                continue;
            }
            if (await sources.ChannelAsync(run.Channel.Id, cancellationToken).ConfigureAwait(false) is null)
            {
                await RemoveAsync(run).ConfigureAwait(false);
                continue;
            }
            UpdateViewers(run, now);
            if (run.IdleSince is { } idle && now - idle >= Idle)
            {
                LogIdleStop(logger, run.Channel.Id, run.ProfileKey ?? "");
                await RemoveAsync(run).ConfigureAwait(false);
                continue;
            }
            await PumpAsync(run, cancellationToken).ConfigureAwait(false);
        }
        foreach (var shift in _shifts.All)
        {
            if (now - shift.LastRequestAt >= Idle || transitions.FindByViewer(shift.ShiftViewer!.Value) is null)
            {
                if (_shifts.Remove(shift))
                    await StopRunAsync(shift).ConfigureAwait(false);
                continue;
            }
            await PumpAsync(shift, cancellationToken).ConfigureAwait(false);
        }
        foreach (var (viewer, last) in _activity)
        {
            if (now - last > Idle * 2 && transitions.FindByViewer(viewer) is null)
                _activity.TryRemove(new KeyValuePair<Guid, DateTimeOffset>(viewer, last));
        }
    }

    /// <summary>
    /// A channel was removed or its audience changed (D-14): a run whose channel row is gone stops at once; otherwise every
    /// viewer of the channel's runs and timeshift streams is checked again without the cache, and one who lost the channel
    /// has its session ended <c>Revoked</c> and leaves.
    /// </summary>
    public async Task ChannelChangedAsync(Guid channelId, CancellationToken cancellationToken)
    {
        var runs = _runs.Values.Where(r => r.Channel.Id == channelId).ToList();
        var shifts = _shifts.All.Where(r => r.Channel.Id == channelId).ToList();
        if (runs.Count == 0 && shifts.Count == 0)
            return;
        if (await sources.ChannelAsync(channelId, cancellationToken).ConfigureAwait(false) is null)
        {
            foreach (var run in runs)
                await RemoveAsync(run).ConfigureAwait(false);
            foreach (var shift in shifts.Where(_shifts.Remove))
                await StopRunAsync(shift).ConfigureAwait(false);
            return;
        }
        var viewers = runs.SelectMany(r =>
        {
            lock (r.Viewers)
                return r.Viewers.ToList();
        }).Concat(shifts.Select(s => s.ShiftViewer!.Value)).Distinct().ToList();
        foreach (var viewerId in viewers)
        {
            if (await sessions.FindAsync(viewerId, cancellationToken).ConfigureAwait(false) is not { } viewer)
                continue;
            var allowed = await access.CheckAsync(viewer.UserId, channelId, bypassCache: true, cancellationToken).ConfigureAwait(false);
            if (allowed.Succeeded)
                continue;
            await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                await PlaybackSessionCleanup.RevokeOpenAsync(db, db.PlaybackSessions.Where(s => s.ViewerId == viewerId), cancellationToken)
                    .ConfigureAwait(false);
                registry.ApplyEnded(db.SessionEndings.Drain());
            }
            foreach (var run in runs)
            {
                lock (run.Viewers)
                {
                    if (run.Viewers.Remove(viewerId) && run.Viewers.Count == 0)
                        run.IdleSince = time.GetUtcNow();
                }
            }
            if (_shifts.Remove(viewerId) is { } shift)
                await StopRunAsync(shift).ConfigureAwait(false);
            LogRevoked(logger, viewerId, channelId);
        }
    }

    /// <summary>Shutdown (order 30): every run and timeshift stream ends, the live folder is removed.</summary>
    public async Task StopAllAsync(CancellationToken cancellationToken)
    {
        var runs = _runs.Values.ToList();
        _runs.Clear();
        var shifts = _shifts.All.ToList();
        foreach (var shift in shifts)
            _shifts.Remove(shift);
        await Task.WhenAll(runs.Concat(shifts).Select(StopRunAsync)).ConfigureAwait(false);
        DeleteFolder(Root);
    }

    public LiveRunsSnapshot Inspect()
    {
        var now = time.GetUtcNow();
        var runs = _runs.Values.Concat(_shifts.All).Select(run =>
        {
            List<Guid> viewers;
            lock (run.Viewers)
                viewers = [.. run.Viewers.Where(v => Counts(v, now))];
            return new LiveRunSnapshot(run.Key, run.Channel.Id, run.IsShift ? null : run.ProfileKey, run.ShiftViewer, run.State, viewers,
                [.. run.Processes.Where(p => !p.HasExited).Select(p => p.ProcessId)], [.. run.ProgramsStarted], run.Discontinuities(),
                run.ReadyCells, run.PeakProcesses, run.Folder);
        }).ToList();
        return new LiveRunsSnapshot(runs, [.. runs.SelectMany(r => r.LiveProcessIds)], [.. _started], _peak);
    }

    // --- Run start and stop -------------------------------------------------------------------------------------------

    private async Task<LiveTvResult<ChannelRun>> EnsureAsync(Guid channelId, string profileKey, Guid? viewerId, CancellationToken cancellationToken)
    {
        var key = RunKey(channelId, profileKey);
        var now = time.GetUtcNow();
        ChannelRun? created = null;
        ChannelRun? replaced = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_runs.TryGetValue(key, out var existing) && existing.State == LiveRunState.Failed)
            {
                _runs.TryRemove(key, out _);
                replaced = existing;
                existing = null;
            }
            if (existing is null)
            {
                var profile = Live.Profiles.FirstOrDefault(p => string.Equals(p.Key, profileKey, StringComparison.Ordinal));
                if (profile is null)
                    return LiveTvResult<ChannelRun>.Fail(404, LiveStreamCodes.NotFound, "Unknown live profile.",
                        ProblemText.Of("problems.request.not_found.livetv_profile"));
                if (await sources.ChannelAsync(channelId, cancellationToken).ConfigureAwait(false) is not { } channel)
                    return LiveTvResult<ChannelRun>.Fail(404, LiveTvErrors.ChannelNotFound, "Channel not found.");
                if (!await space.HasSpaceAsync(cancellationToken).ConfigureAwait(false))
                    return Capacity("No space in the transcode folder for a channel run.", ProblemText.Of("problems.livetv.capacity.transcode_space"));
                if (_runs.Values.Count(r => r.State == LiveRunState.Running) >= MaxActiveChannels())
                    return Capacity("LiveTv:MaxActiveChannels channel runs are running.", ProblemText.Of("problems.livetv.capacity"));
                if (!transitions.TryAcquireRunSlot(key))
                    return Capacity("Playback:ServerMaxTranscodes is reached.", ProblemText.Of("problems.livetv.capacity.server_transcodes"));
                existing = new ChannelRun(key, channel, profileKey, profile, new SegmentGrid(channel.Epoch, Live.SegmentSeconds),
                    Path.Combine(Root, channelId.ToString("N"), profileKey), now) { HoldsSlot = true, IdleSince = viewerId is null ? now : null };
                _runs[key] = existing;
                created = existing;
            }
            if (viewerId is { } viewer)
            {
                _activity[viewer] = now;
                lock (existing.Viewers)
                {
                    existing.Viewers.Add(viewer);
                    existing.IdleSince = null;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
        if (replaced is not null)
            await StopRunAsync(replaced).ConfigureAwait(false);
        if (created is null)
            return LiveTvResult<ChannelRun>.Ok(_runs.GetValueOrDefault(key) ?? throw new InvalidOperationException("The run vanished."));
        try
        {
            DeleteFolder(created.Folder);
            Directory.CreateDirectory(created.ProcessFolder);
            LogRunStarted(logger, channelId, profileKey);
            await PumpAsync(created, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await RemoveAsync(created).ConfigureAwait(false);
            throw;
        }
        return LiveTvResult<ChannelRun>.Ok(created);
    }

    private int MaxActiveChannels() => Live.MaxActiveChannels > 0 ? Live.MaxActiveChannels : Math.Max(1, Environment.ProcessorCount / 2);

    private async Task RemoveAsync(ChannelRun run)
    {
        if (_runs.TryRemove(new KeyValuePair<string, ChannelRun>(run.Key, run)))
            await StopRunAsync(run).ConfigureAwait(false);
    }

    /// <summary>Stops every process (SIGTERM, 5 s, kill), removes the folder and releases the run slot in <c>finally</c>.</summary>
    private async Task StopRunAsync(ChannelRun run)
    {
        await run.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            run.Stopped = true;
            await StopProcessesAsync(run).ConfigureAwait(false);
            DeleteFolder(run.Folder);
        }
        finally
        {
            ReleaseSlot(run);
            run.Gate.Release();
        }
    }

    private void ReleaseSlot(ChannelRun run)
    {
        if (run.HoldsSlot)
        {
            run.HoldsSlot = false;
            transitions.ReleaseRunSlot(run.Key);
        }
    }

    private static async Task StopProcessesAsync(ChannelRun run)
    {
        await Task.WhenAll(run.Processes.Select(p => p.StopAsync())).ConfigureAwait(false);
        foreach (var process in run.Processes)
        {
            process.Handled = true;
            process.Dispose();
        }
        run.Processes.Clear();
    }

    private async Task FailAsync(ChannelRun run, string error)
    {
        run.State = LiveRunState.Failed;
        run.LastRequestAt = time.GetUtcNow();
        LogRunFailed(logger, run.Channel.Id, run.ProfileKey ?? "", error);
        try
        {
            await StopProcessesAsync(run).ConfigureAwait(false);
        }
        finally
        {
            ReleaseSlot(run);
        }
    }

    // --- Viewers ------------------------------------------------------------------------------------------------------

    private bool Counts(Guid viewerId, DateTimeOffset now) =>
        _activity.TryGetValue(viewerId, out var last) && now - last < Idle
        && transitions.FindByViewer(viewerId) is { } sessionId
        && (registry.Find(sessionId)?.Decision.Mode == PlaybackMode.Live || sessions.IsJoining(viewerId));

    private void UpdateViewers(ChannelRun run, DateTimeOffset now)
    {
        lock (run.Viewers)
        {
            DateTimeOffset? stoppedAt = null;
            foreach (var viewer in run.Viewers.ToList())
            {
                if (Counts(viewer, now))
                    continue;
                run.Viewers.Remove(viewer);
                var at = _activity.TryGetValue(viewer, out var last) && now - last >= Idle ? last + Idle : now;
                stoppedAt = stoppedAt is { } earlier && earlier > at ? earlier : at;
            }
            if (run.Viewers.Count == 0)
                run.IdleSince ??= stoppedAt ?? now;
        }
    }

    // --- Pump ---------------------------------------------------------------------------------------------------------

    private async Task PumpAsync(ChannelRun run, CancellationToken cancellationToken)
    {
        await run.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (run.Stopped || run.State != LiveRunState.Running)
                return;
            await AdvanceAsync(run).ConfigureAwait(false);
            await ScheduleAsync(run, cancellationToken).ConfigureAwait(false);
            await AdvanceAsync(run).ConfigureAwait(false);
        }
        finally
        {
            run.Gate.Release();
        }
    }

    /// <summary>Collects output and handles process exits without the database; called under the run's gate.</summary>
    private async Task AdvanceAsync(ChannelRun run)
    {
        if (run.Stopped || run.State != LiveRunState.Running)
            return;
        foreach (var process in run.Processes.ToList())
        {
            var exited = process.HasExited;
            Collect(run, process);
            if (exited && !process.Handled)
                await HandleExitAsync(run, process).ConfigureAwait(false);
            if (run.State != LiveRunState.Running)
                return;
        }
        foreach (var done in run.Processes.Where(p => p.Handled))
            DeleteFolder(done.Folder);
        run.Processes.RemoveAll(p => p.Handled);
        run.Freeze();
        var now = time.GetUtcNow();
        run.Trim(run.Window(run.ChannelTime(now), Live));
    }

    private void Collect(ChannelRun run, ProgramProcess process)
    {
        var fragments = process.Collect();
        if (process.InitHash is { } hash && process.InitPath is { } path && run.InitFile(hash) is null)
        {
            run.AddInit(hash, path);
            LogInit(logger, run.Channel.Id, run.Key, hash, process.Encoder, run.Profile.Key,
                _ffmpegVersion.Value.IsCompletedSuccessfully ? _ffmpegVersion.Value.Result : "");
        }
        run.Add(fragments);
    }

    private async Task HandleExitAsync(ChannelRun run, ProgramProcess process)
    {
        process.Handled = true;
        var exitCode = process.Process.ExitCode;
        var error = process.Errors.IsCompletedSuccessfully ? LastLine(process.Errors.Result) : "";
        process.Dispose();
        if (process.Stopping)
            return;
        if (exitCode == 0)
        {
            run.Crashes = 0;
            return;
        }
        if (HardwareKinds.FamilyOf(process.Encoder) != HardwareKinds.None && process.InitHash is null)
        {
            run.SoftwareOnly = true;
            LogEncoderFallback(logger, run.Channel.Id, process.Encoder, error);
            Start(run, process.Source, process.Start);
            return;
        }
        run.Crashes++;
        LogCrash(logger, run.Channel.Id, process.Source.ProgramId, exitCode, error);
        if (run.Crashes >= 2)
        {
            await FailAsync(run, error).ConfigureAwait(false);
            return;
        }
        var cell = run.FirstIncompleteCell(process);
        run.DropFrom(process.Index, cell);
        var restart = run.Grid.StartOf(cell) > process.Start ? run.Grid.StartOf(cell) : process.Start;
        if (run.Frames.FrameOf(restart) < run.Frames.FrameOf(process.Source.EndsAt))
            Start(run, process.Source, restart);
    }

    /// <summary>Starts the due program processes (D-11) and switches a purged program to the slate; under the run's gate.</summary>
    private async Task ScheduleAsync(ChannelRun run, CancellationToken cancellationToken)
    {
        if (run.Stopped || run.State != LiveRunState.Running)
            return;
        var channelNow = run.ChannelTime(time.GetUtcNow());
        var nowCell = run.Grid.StartOf(run.Grid.CellOf(channelNow));
        if (run.PlannedUntil is null)
            await StartFromAsync(run, channelNow, cancellationToken).ConfigureAwait(false);
        while (run.PlannedUntil is { } planned && run.OccupiedSlots < 2 && channelNow.AddSeconds(Live.AheadSeconds) >= planned.AddSeconds(-Live.LeadSeconds))
        {
            if (!await RefreshChannelAsync(run, cancellationToken).ConfigureAwait(false)
                || await sources.ProgramFromAsync(run.Channel.Id, planned, run.Channel.Rules, cancellationToken).ConfigureAwait(false) is not { } next)
                break;
            if (next.EndsAt <= nowCell)
                await StartFromAsync(run, channelNow, cancellationToken).ConfigureAwait(false);
            else
                await StartProgramAsync(run, next, next.StartsAt > planned ? next.StartsAt : planned, cancellationToken).ConfigureAwait(false);
            if (run.PlannedUntil == planned)
                break;
        }
        await SlatePurgedAsync(run, channelNow, cancellationToken).ConfigureAwait(false);
        WarnBehind(run, channelNow);
    }

    /// <summary>Fresh start or after a jump: the program covering the cell before now starts at that cell (never before a shift's <c>at</c>).</summary>
    private async Task StartFromAsync(ChannelRun run, DateTimeOffset channelNow, CancellationToken cancellationToken)
    {
        var nowCell = run.Grid.CellOf(channelNow);
        var from = run.Grid.StartOf(nowCell - 1);
        if (run.ShiftAt is { } at && from < at)
            from = at;
        if (!await RefreshChannelAsync(run, cancellationToken).ConfigureAwait(false))
            return;
        var program = await sources.ProgramFromAsync(run.Channel.Id, from, run.Channel.Rules, cancellationToken).ConfigureAwait(false);
        if (program is not null && program.EndsAt <= run.Grid.StartOf(nowCell) && !run.IsShift)
            program = await sources.ProgramFromAsync(run.Channel.Id, run.Grid.StartOf(nowCell), run.Channel.Rules, cancellationToken).ConfigureAwait(false);
        if (program is null)
            return;
        var start = program.StartsAt > from ? program.StartsAt : from;
        run.TimelineStarts.Add(run.Frames.FrameOf(start));
        await StartProgramAsync(run, program, start, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> RefreshChannelAsync(ChannelRun run, CancellationToken cancellationToken)
    {
        if (await sources.ChannelAsync(run.Channel.Id, cancellationToken).ConfigureAwait(false) is not { } channel)
            return false;
        run.Channel = channel with { Epoch = run.Channel.Epoch };
        return true;
    }

    private async Task StartProgramAsync(ChannelRun run, ProgramSource program, DateTimeOffset start, CancellationToken cancellationToken)
    {
        run.PlannedUntil = program.EndsAt;
        if (run.Frames.FrameOf(program.EndsAt) <= run.Frames.FrameOf(start))
            return;
        if (!await space.HasSpaceAsync(cancellationToken).ConfigureAwait(false))
        {
            LogNoSpace(logger, run.Channel.Id, program.ProgramId);
            program = ProgramSource.Slate(program.ProgramId, program.Role, program.StartsAt, program.EndsAt);
        }
        _ = _ffmpegVersion.Value;
        Start(run, program, start);
    }

    private void Start(ChannelRun run, ProgramSource source, DateTimeOffset start)
    {
        if (source.IsSlate && run.SlateLogged.Add(source.ProgramId))
            LogSlate(logger, run.Channel.Id, source.ProgramId);
        var logo = run.Channel.LogoHash is { } hash ? logos.Find(run.Channel.Id, hash)?.Path : null;
        var index = run.ProcessCount++;
        var folder = Path.Combine(run.ProcessFolder, string.Create(CultureInfo.InvariantCulture, $"{source.ProgramId}-{index}"));
        var encoder = new ProgramEncoder(Encoder(run), features.Filters, processOptions.Threads, options.ReadRate, settings.Transcode.VaapiDevice,
            BurstSeconds(run, start));
        ProgramCommandResult command;
        try
        {
            command = ProgramCommand.Build(source, run.Channel.Rules, run.Profile, Live, encoder, run.Grid, start, logo, folder);
        }
        catch (ArgumentException)
        {
            source = ProgramSource.Slate(source.ProgramId, source.Role, source.StartsAt, source.EndsAt);
            if (run.SlateLogged.Add(source.ProgramId))
                LogSlate(logger, run.Channel.Id, source.ProgramId);
            command = ProgramCommand.Build(source, run.Channel.Rules, run.Profile, Live, encoder, run.Grid, start, logo, folder);
        }
        var arguments = options.ArgumentsHook?.Invoke(index, command.Arguments) ?? command.Arguments;
        var process = ProgramProcess.Launch(index, source, start, run.Frames.FrameOf(start), run.Frames.FrameOf(source.EndsAt), folder, run.Folder,
            encoder.Encoder, run.Profile.Fps, command, arguments);
        run.Processes.Add(process);
        run.ProgramsStarted.Add(source.ProgramId);
        run.ActivePrograms[source.ProgramId] = source;
        run.FirstCell ??= run.Grid.CellOf(start);
        _started.Enqueue(process.ProcessId);
        run.PeakProcesses = Math.Max(run.PeakProcesses, run.AliveProcesses);
        var alive = _runs.Values.Concat(_shifts.All).Distinct().Sum(r => r.AliveProcesses);
        InterlockedMax(ref _peak, alive);
        LogProcessStarted(logger, run.Channel.Id, source.ProgramId, encoder.Encoder);
    }

    private string Encoder(ChannelRun run)
    {
        var current = capabilities.Current;
        if (!run.SoftwareOnly && current.HardwareAvailable && HardwareKinds.Encoder(current.Hardware, VideoCodecs.H264) is { } hardware
            && current.VideoEncoders.Contains(hardware))
            return hardware;
        return "libx264";
    }

    /// <summary>
    /// A program whose row lost its item (purge) turns to the slate at the first cell no playlist listed yet and that its
    /// process did not finish: published segments never change.
    /// </summary>
    private async Task SlatePurgedAsync(ChannelRun run, DateTimeOffset channelNow, CancellationToken cancellationToken)
    {
        var limit = run.Grid.CellOf(channelNow.AddSeconds(Live.AheadSeconds));
        foreach (var id in run.ActivePrograms.Where(p => p.Value.EndsAt <= run.Grid.StartOf(limit + 1)).Select(p => p.Key).ToList())
            run.ActivePrograms.Remove(id);
        var candidates = run.ActivePrograms.Values.Where(p => !p.IsSlate && !run.Slated.Contains(p.ProgramId)).ToList();
        if (candidates.Count == 0)
            return;
        var items = await sources.ItemsAsync([.. candidates.Select(c => c.ProgramId)], cancellationToken).ConfigureAwait(false);
        foreach (var program in candidates.Where(c => !items.TryGetValue(c.ProgramId, out var item) || item is null))
        {
            run.Slated.Add(program.ProgramId);
            foreach (var process in run.Processes.Where(p => p.Source.ProgramId == program.ProgramId).ToList())
            {
                Collect(run, process);
                await process.StopAsync().ConfigureAwait(false);
                process.Handled = true;
                process.Dispose();
                DeleteFolder(process.Folder);
                run.Processes.Remove(process);
            }
            var cell = Math.Min(run.FirstIncompleteCell(program.ProgramId, program.StartsAt), limit + 1);
            run.DropProgramFrom(program.ProgramId, cell);
            var at = run.Grid.StartOf(cell) > program.StartsAt ? run.Grid.StartOf(cell) : program.StartsAt;
            LogPurged(logger, run.Channel.Id, program.ProgramId);
            if (run.Frames.FrameOf(at) < run.Frames.FrameOf(program.EndsAt))
                Start(run, ProgramSource.Slate(program.ProgramId, program.Role, program.StartsAt, program.EndsAt), at);
        }
    }

    private void WarnBehind(ChannelRun run, DateTimeOffset channelNow)
    {
        var now = time.GetUtcNow();
        if (run.LastBehindWarning is { } last && now - last < BehindWarningEvery)
            return;
        foreach (var process in run.Processes.Where(p => !p.HasExited))
        {
            if (run.ProducedUntil(process) >= channelNow.AddSeconds(-Live.SegmentSeconds) || process.Start >= channelNow.AddSeconds(-Live.SegmentSeconds))
                continue;
            run.LastBehindWarning = now;
            var error = TranscodeManager.CleanError(process.LastLine);
            LogBehind(logger, run.Channel.Id, process.Source.ProgramId, process.Encoder, error);
            return;
        }
    }

    // --- Stream answers -----------------------------------------------------------------------------------------------

    private ChannelRun? Find(LiveStreamKey key)
    {
        var run = key.ShiftRev is { } rev ? _shifts.Find(key.ViewerId, rev)
            : key.Profile is { } profile ? _runs.GetValueOrDefault(RunKey(key.ChannelId, profile)) : null;
        if (run is null || run.Channel.Id != key.ChannelId)
            return null;
        run.LastRequestAt = time.GetUtcNow();
        return run;
    }

    private static LiveStreamAnswer? Refused(ChannelRun run) =>
        run.State == LiveRunState.Failed ? Unavailable() : run.Stopped ? NotFound() : null;

    private async Task<(LiveStreamAnswer? Answer, bool Wait)> SegmentNowAsync(ChannelRun run, long sequence)
    {
        await AdvanceAsync(run).ConfigureAwait(false);
        if (run.State != LiveRunState.Running || run.Stopped)
            return (null, false);
        var channelNow = run.ChannelTime(time.GetUtcNow());
        var window = run.Window(channelNow, Live);
        var limit = run.Grid.CellOf(channelNow.AddSeconds(Live.AheadSeconds));
        if (sequence < 0 || sequence > limit || sequence < (run.FirstCell ?? 0))
            return (NotFound(), false);
        if (run.Ready(sequence) is { } cell)
            return (new LiveStreamAnswer(200, Files: [.. cell.Fragments.Select(f => f.File)], FirstFragmentAt: cell.Start), false);
        if (window.FirstSequence is { } first && sequence < first)
            return (NotFound(), false);
        return (null, true);
    }

    private static async Task<T> UnderGateAsync<T>(ChannelRun run, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        await run.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            run.Gate.Release();
        }
    }

    /// <summary>
    /// A process that starts behind now (fresh start at the cell before now, crash restart) reads up to the end of the cell
    /// of now + AheadSeconds at once, so the window reaches its end at encoder speed instead of staying behind by the
    /// start offset (LIVE_TV S1 spike: burst up to the edge plus one segment).
    /// </summary>
    private int BurstSeconds(ChannelRun run, DateTimeOffset start)
    {
        var behind = run.ChannelTime(time.GetUtcNow()) - start;
        return behind > TimeSpan.Zero ? Live.AheadSeconds + Live.SegmentSeconds + (int)Math.Ceiling(behind.TotalSeconds) : Live.AheadSeconds;
    }

    private DateTimeOffset Deadline() => TimeProvider.System.GetUtcNow().AddSeconds(Live.SegmentSeconds * 2);

    private ChannelRunInfo Info(ChannelRun run)
    {
        lock (run.Viewers)
            return new ChannelRunInfo(run.Channel.Id, run.ProfileKey ?? "", run.StartedAt, run.Viewers.Count);
    }

    private static LiveStreamAnswer NotFound() => new(404, LiveStreamCodes.NotFound);

    private static LiveStreamAnswer Unavailable() => new(503, LiveStreamCodes.Unavailable);

    private static LiveTvResult<ChannelRun> Capacity(string message, ProblemText text) => LiveTvResult<ChannelRun>.Fail(429, LiveTvErrors.Capacity, message, text);

    private static LiveTvResult<T> Fail<T>(LiveTvResult<ChannelRun> failed) => LiveTvResult<T>.Fail(failed);

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private static string LastLine(string errors) =>
        TranscodeManager.CleanError(errors.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "");

    internal static void DeleteFolder(string folder)
    {
        for (var attempt = 0; attempt < 3 && Directory.Exists(folder); attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // FFmpeg may still close a file; the next attempt or the next start removes it.
            }
        }
    }

    private static async Task<string> FfmpegVersionAsync()
    {
        if (FfmpegTools.Ffmpeg is not { } ffmpeg)
            return "";
        var result = await FfmpegTools.RunAsync(ffmpeg, ["-hide_banner", "-version"], TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Live run of channel {ChannelId} ({Profile}) started")]
    private static partial void LogRunStarted(ILogger logger, Guid channelId, string profile);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live run of channel {ChannelId} ({Profile}) stopped after the idle time")]
    private static partial void LogIdleStop(ILogger logger, Guid channelId, string profile);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Live run of channel {ChannelId}: program {ProgramId} started ({Encoder})")]
    private static partial void LogProcessStarted(ILogger logger, Guid channelId, long programId, string encoder);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live run {RunKey} of channel {ChannelId}: new init {InitHash} ({Encoder}, profile {Profile}, {FfmpegVersion})")]
    private static partial void LogInit(ILogger logger, Guid channelId, string runKey, string initHash, string encoder, string profile, string ffmpegVersion);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId}: hardware encoder {Encoder} failed, the run continues in software: {Error}")]
    private static partial void LogEncoderFallback(ILogger logger, Guid channelId, string encoder, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId}: FFmpeg of program {ProgramId} exited with {ExitCode}: {Error}")]
    private static partial void LogCrash(ILogger logger, Guid channelId, long programId, int exitCode, string error);

    [LoggerMessage(Level = LogLevel.Error, Message = "Live run of channel {ChannelId} ({Profile}) failed: {Error}")]
    private static partial void LogRunFailed(ILogger logger, Guid channelId, string profile, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId}: program {ProgramId} plays the slate")]
    private static partial void LogSlate(ILogger logger, Guid channelId, long programId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId}: no transcode space for program {ProgramId}, playing the slate")]
    private static partial void LogNoSpace(ILogger logger, Guid channelId, long programId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId}: the item of program {ProgramId} is gone, the slate follows")]
    private static partial void LogPurged(ILogger logger, Guid channelId, long programId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Live run of channel {ChannelId} is slower than real time at program {ProgramId} ({Encoder}): {Error}")]
    private static partial void LogBehind(ILogger logger, Guid channelId, long programId, string encoder, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Live viewer {ViewerId} lost channel {ChannelId}: session revoked")]
    private static partial void LogRevoked(ILogger logger, Guid viewerId, Guid channelId);
}
