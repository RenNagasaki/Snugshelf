using System.Globalization;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The produced timeline of one channel run or timeshift stream: program processes, fragments, ready cells, inits and the
/// window (plan D-2, D-9). Not thread-safe: <see cref="ChannelRuns"/> calls it only under <see cref="Gate"/>.
/// <list type="bullet">
/// <item>A cell is ready when its fragments follow each other without a gap and the last one ends at the cell end; from
/// then on it never changes. A mismatch cell keeps only the fragments of its newest init (<see cref="SegmentGrid.Cells"/>).</item>
/// <item>The discontinuity sequence of a playlist counts the init changes of every cell before the window.</item>
/// </list>
/// </summary>
internal sealed class ChannelRun
{
    private readonly List<RunFragment> _fragments = [];
    private readonly SortedDictionary<long, LiveCell> _ready = [];
    private readonly Dictionary<string, string> _inits = new(StringComparer.Ordinal);
    private long _removedChanges;
    private string? _lastRemovedInit;
    private long _trimmedBelow = long.MinValue;

    public ChannelRun(string key, RunChannel channel, string? profileKey, LiveTvProfile profile, SegmentGrid grid, string folder, DateTimeOffset startedAt,
        Guid? shiftViewer = null, string? rev = null, DateTimeOffset? shiftAt = null)
    {
        Key = key;
        Channel = channel;
        ProfileKey = profileKey;
        Profile = profile;
        Grid = grid;
        Frames = new FrameGrid(grid.Epoch, profile.Fps);
        Folder = folder;
        StartedAt = startedAt;
        LastRequestAt = startedAt;
        ShiftViewer = shiftViewer;
        Rev = rev;
        ShiftAt = shiftAt;
    }

    public string Key { get; }

    public RunChannel Channel { get; set; }

    public string? ProfileKey { get; }

    public LiveTvProfile Profile { get; }

    public SegmentGrid Grid { get; }

    public FrameGrid Frames { get; }

    public string Folder { get; }

    public string ProcessFolder => Path.Combine(Folder, "run");

    public DateTimeOffset StartedAt { get; }

    public Guid? ShiftViewer { get; }

    public string? Rev { get; }

    public DateTimeOffset? ShiftAt { get; }

    public bool IsShift => ShiftViewer is not null;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public LiveRunState State { get; set; } = LiveRunState.Running;

    public bool Stopped { get; set; }

    public DateTimeOffset LastRequestAt { get; set; }

    public HashSet<Guid> Viewers { get; } = [];

    public DateTimeOffset? IdleSince { get; set; }

    /// <summary>True once a playlist window reached the cell before the one of now + AheadSeconds; until then playlist requests wait.</summary>
    public bool Filled { get; set; }

    public List<ProgramProcess> Processes { get; } = [];

    public List<long> ProgramsStarted { get; } = [];

    public int ProcessCount { get; set; }

    public int PeakProcesses { get; set; }

    public bool SoftwareOnly { get; set; }

    /// <summary>Unexpected exits of the program process start that has not ended cleanly yet.</summary>
    public int Crashes { get; set; }

    /// <summary>End of the newest program a process was started for (channel time); <c>null</c> before the first.</summary>
    public DateTimeOffset? PlannedUntil { get; set; }

    public DateTimeOffset? LastBehindWarning { get; set; }

    public HashSet<long> SlateLogged { get; } = [];

    /// <summary>Programs a process was started for that may still hold unpublished cells (purge check), by program id.</summary>
    public Dictionary<long, ProgramSource> ActivePrograms { get; } = [];

    /// <summary>Programs that switched to the slate after their item was purged.</summary>
    public HashSet<long> Slated { get; } = [];

    /// <summary>
    /// Frames where the produced timeline begins without a predecessor (the first process start, a start after a jump):
    /// a cell may start there instead of at its own start.
    /// </summary>
    public HashSet<long> TimelineStarts { get; } = [];

    /// <summary>The cell of the first process start; earlier cells are never produced.</summary>
    public long? FirstCell { get; set; }

    public bool HoldsSlot { get; set; }

    public int AliveProcesses => Processes.Count(p => !p.HasExited);

    /// <summary>Program processes that hold a place of the two: running, or exited and not handled yet (a restart may follow).</summary>
    public int OccupiedSlots => Processes.Count(p => !p.Handled);

    /// <summary>Channel time of the schedule clock: the clock itself, for a timeshift stream <c>at</c> plus the time since its start.</summary>
    public DateTimeOffset ChannelTime(DateTimeOffset now) => ShiftAt is { } at ? at + (now - StartedAt) : now;

    public DateTimeOffset TimeOf(long frame) => Grid.Epoch + TimeSpan.FromTicks((long)Math.Round((decimal)frame * TimeSpan.TicksPerSecond / Profile.Fps));

    public long CellEndFrame(long cell) => Frames.FrameOf(Grid.StartOf(cell + 1));

    public IReadOnlyList<long> ReadyCells => [.. _ready.Keys];

    public void Add(IEnumerable<RunFragment> fragments)
    {
        foreach (var fragment in fragments)
        {
            if (_ready.ContainsKey(Grid.CellOf(TimeOf(fragment.StartFrame))))
            {
                TryDelete(fragment.File);
                continue;
            }
            _fragments.Add(fragment);
        }
    }

    public void AddInit(string hash, string path) => _inits.TryAdd(hash, path);

    /// <summary>
    /// Freezes every cell that became complete: its fragments cover it without a gap from its start (or from a timeline
    /// start) to its end, so a fragment of an earlier program that arrives later cannot be missing. The fragments a
    /// mismatch cell dropped are deleted.
    /// </summary>
    public void Freeze()
    {
        var byFile = _fragments.ToDictionary(f => f.File, StringComparer.Ordinal);
        var live = _fragments.Select(f => new LiveFragment(f.File, TimeOf(f.StartFrame), (double)f.Frames / Profile.Fps, f.InitHash));
        foreach (var cell in Grid.Cells(live))
        {
            if (_ready.ContainsKey(cell.Sequence))
                continue;
            var raw = _fragments.Where(f => Grid.CellOf(TimeOf(f.StartFrame)) == cell.Sequence).OrderBy(f => f.StartFrame).ToList();
            var startsTimeline = raw[0].StartFrame == Frames.FrameOf(Grid.StartOf(cell.Sequence)) || TimelineStarts.Contains(raw[0].StartFrame);
            var contiguous = raw.Zip(raw.Skip(1)).All(p => p.First.StartFrame + p.First.Frames == p.Second.StartFrame);
            if (!startsTimeline || !contiguous || raw[^1].StartFrame + raw[^1].Frames < CellEndFrame(cell.Sequence))
                continue;
            _ready[cell.Sequence] = cell;
            var kept = cell.Fragments.Select(f => f.File).ToHashSet(StringComparer.Ordinal);
            foreach (var dropped in _fragments.Where(f => Grid.CellOf(TimeOf(f.StartFrame)) == cell.Sequence && !kept.Contains(f.File)).ToList())
            {
                TryDelete(dropped.File);
                _fragments.Remove(dropped);
            }
        }
    }

    /// <summary>Drops the fragments of process <paramref name="process"/> from <paramref name="fromCell"/> on (a crash restart).</summary>
    public void DropFrom(int process, long fromCell)
    {
        foreach (var fragment in _fragments.Where(f => f.Process == process && Grid.CellOf(TimeOf(f.StartFrame)) >= fromCell).ToList())
        {
            TryDelete(fragment.File);
            _fragments.Remove(fragment);
        }
    }

    /// <summary>
    /// Drops every fragment of <paramref name="programId"/> from <paramref name="fromCell"/> on and opens the cells holding
    /// them again; the caller makes sure no playlist listed those cells yet.
    /// </summary>
    public void DropProgramFrom(long programId, long fromCell)
    {
        foreach (var fragment in _fragments.Where(f => f.ProgramId == programId && Grid.CellOf(TimeOf(f.StartFrame)) >= fromCell).ToList())
        {
            _ready.Remove(Grid.CellOf(TimeOf(fragment.StartFrame)));
            TryDelete(fragment.File);
            _fragments.Remove(fragment);
        }
    }

    /// <summary>The first cell after the produced fragments of a process that is not complete: where a restart begins.</summary>
    public long FirstIncompleteCell(ProgramProcess process) => FirstIncompleteCell(f => f.Process == process.Index, process.Start);

    /// <summary>The first cell after the produced fragments of a program that is not complete.</summary>
    public long FirstIncompleteCell(long programId, DateTimeOffset start) => FirstIncompleteCell(f => f.ProgramId == programId, start);

    private long FirstIncompleteCell(Func<RunFragment, bool> filter, DateTimeOffset start)
    {
        var own = _fragments.Where(filter).OrderBy(f => f.StartFrame).ToList();
        if (own.Count == 0)
            return Grid.CellOf(start);
        var last = own[^1];
        var cell = Grid.CellOf(TimeOf(last.StartFrame));
        return last.StartFrame + last.Frames >= CellEndFrame(cell) ? cell + 1 : cell;
    }

    /// <summary>End of the produced timeline of a process (channel time), for the slower-than-real-time warning.</summary>
    public DateTimeOffset ProducedUntil(ProgramProcess process) => TimeOf(process.StartFrame + process.ProducedFrames);

    /// <summary>
    /// The window over the ready cells before the first cell a running process still owes: two processes produce in
    /// parallel, and a later program's cells must not push the window (and the deletion) over a hole being filled.
    /// </summary>
    public LiveWindow Window(DateTimeOffset channelNow, LiveTvSettings settings)
    {
        long? hole = null;
        foreach (var process in Processes.Where(p => !p.Handled))
        {
            var last = Grid.CellOf(TimeOf(process.EndFrame - 1));
            // Cells the window already let go of are no hole: a program longer than the window keeps producing past them.
            for (var cell = Math.Max(Grid.CellOf(process.Start), _trimmedBelow); cell <= last; cell++)
            {
                if (_ready.ContainsKey(cell))
                    continue;
                hole = hole is { } known && known < cell ? known : cell;
                break;
            }
        }
        return LiveWindow.Of(Grid, [.. _ready.Values.Where(c => hole is not { } h || c.Sequence < h)], channelNow, settings.AheadSeconds,
            settings.WindowSegments, settings.KeepSegments);
    }

    /// <summary>Deletes the cells the window let go and every init no kept fragment and no running process references.</summary>
    public void Trim(LiveWindow window)
    {
        foreach (var sequence in window.Delete)
        {
            if (!_ready.Remove(sequence, out var cell))
                continue;
            if (_lastRemovedInit is not null && !string.Equals(_lastRemovedInit, cell.InitHash, StringComparison.Ordinal))
                _removedChanges++;
            _lastRemovedInit = cell.InitHash;
            foreach (var fragment in cell.Fragments)
            {
                TryDelete(fragment.File);
                _fragments.RemoveAll(f => string.Equals(f.File, fragment.File, StringComparison.Ordinal));
            }
        }
        if (window.Delete.Count > 0)
        {
            var oldestKept = window.Delete[^1] + 1;
            _trimmedBelow = Math.Max(_trimmedBelow, oldestKept);
            foreach (var stale in _fragments.Where(f => Grid.CellOf(TimeOf(f.StartFrame)) < oldestKept && !_ready.ContainsKey(Grid.CellOf(TimeOf(f.StartFrame)))).ToList())
            {
                TryDelete(stale.File);
                _fragments.Remove(stale);
            }
        }
        var used = _fragments.Select(f => f.InitHash).Concat(Processes.Where(p => !p.HasExited).Select(p => p.InitHash)).OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (hash, path) in _inits.Where(i => !used.Contains(i.Key)).ToList())
        {
            TryDelete(path);
            _inits.Remove(hash);
        }
    }

    /// <summary>Init changes before the window's first segment, including the change into it.</summary>
    public long DiscontinuitySequence(LiveWindow window)
    {
        if (window.FirstSequence is not { } first)
            return 0;
        var count = _removedChanges;
        var previous = _lastRemovedInit;
        foreach (var cell in _ready.Values.Where(c => c.Sequence <= first))
        {
            if (previous is not null && !string.Equals(previous, cell.InitHash, StringComparison.Ordinal))
                count++;
            previous = cell.InitHash;
        }
        return count;
    }

    /// <summary>Every init change between consecutive ready cells since the run started.</summary>
    public long Discontinuities()
    {
        var count = _removedChanges;
        var previous = _lastRemovedInit;
        foreach (var cell in _ready.Values)
        {
            if (previous is not null && !string.Equals(previous, cell.InitHash, StringComparison.Ordinal))
                count++;
            previous = cell.InitHash;
        }
        return count;
    }

    public LiveCell? Ready(long sequence) => _ready.GetValueOrDefault(sequence);

    public string? InitFile(string hash) => _inits.TryGetValue(hash, out var path) && File.Exists(path) ? path : null;

    public string PlaylistText(LiveWindow window) => LivePlaylist.Render(window, DiscontinuitySequence(window));

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Key} ({State})");

    public static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Removed with the run folder at the latest.
        }
    }
}
