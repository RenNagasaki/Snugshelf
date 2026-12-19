using System.Globalization;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// Plays the builder's part around <see cref="ScheduleEngine"/> in memory: the materialized programs and positions,
/// <see cref="ResumeState"/> per the engine's contract, <c>RebuildFrom</c> (keep up to the end of the running program, cut
/// a running item-less fallback, rewind the lost units) and the item catalog for <c>LastContent</c>.
/// </summary>
internal sealed class ScheduleHarness
{
    public static readonly DateTimeOffset Monday = new(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);

    public const WeekDays EveryDay = WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday
        | WeekDays.Friday | WeekDays.Saturday | WeekDays.Sunday;

    private static int _ids;

    private readonly ScheduleCalendar _calendar = new();

    private readonly Dictionary<Guid, SourceItem> _catalog = [];

    public ScheduleHarness(DateTimeOffset epoch, long seed = 42, int? roundStartMinutes = null, TimeZoneInfo? zone = null)
    {
        Channel = new EngineChannel(seed, zone ?? TimeZoneInfo.Utc, roundStartMinutes, epoch);
        Engine = new ScheduleEngine(new TestPlanner(_calendar), _calendar);
    }

    public ScheduleEngine Engine { get; }

    public EngineChannel Channel { get; set; }

    public List<EngineBlock> Blocks { get; } = [];

    public List<EngineEntry> Entries { get; } = [];

    public Dictionary<Guid, List<SourceItem>> Sources { get; } = [];

    public List<FillerRule> ChannelFillers { get; } = [];

    public Dictionary<Guid, List<FillerRule>> BlockFillers { get; } = [];

    public List<EngineProgram> Programs { get; private set; } = [];

    public Dictionary<Guid, EntryPosition> Positions { get; private set; } = [];

    public int MaxPrograms { get; set; } = EngineInput.ProductionMaxPrograms;

    public IReadOnlyDictionary<string, long> Counters { get; private set; } = new Dictionary<string, long>();

    /// <summary>The same channel, schedule, sources and fillers without any program or position.</summary>
    public ScheduleHarness Fresh()
    {
        var copy = new ScheduleHarness(Channel.Epoch) { Channel = Channel, MaxPrograms = MaxPrograms };
        copy.Blocks.AddRange(Blocks);
        copy.Entries.AddRange(Entries);
        foreach (var (entryId, source) in Sources)
            copy.Sources[entryId] = [.. source];
        copy.ChannelFillers.AddRange(ChannelFillers);
        foreach (var (blockId, rules) in BlockFillers)
            copy.BlockFillers[blockId] = [.. rules];
        foreach (var item in _catalog.Values)
            copy._catalog.TryAdd(item.ItemId, item);
        return copy;
    }

    /// <summary><see cref="Fresh"/> with the programs and positions materialized so far.</summary>
    public ScheduleHarness Copy()
    {
        var copy = Fresh();
        copy.Programs = [.. Programs];
        copy.Positions = new Dictionary<Guid, EntryPosition>(Positions);
        return copy;
    }

    public static Guid NewId() => new(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-0000-0000-{Interlocked.Increment(ref _ids):D12}"));

    public EngineBlock Block(WeekDays days, int hour, int minute = 0)
    {
        var block = new EngineBlock(NewId(), Blocks.Count, days, new TimeOnly(hour, minute));
        Blocks.Add(block);
        return block;
    }

    public EngineEntry Entry(EngineBlock block, IEnumerable<SourceItem> source, ScheduleOrder order = ScheduleOrder.Chronological,
        SchedulePlayMode mode = SchedulePlayMode.One, int? count = null, int? durationMinutes = null, TimeOnly? fixedStart = null,
        int? minRepeatDistance = null, string? customTitle = null, bool keepTogether = false,
        ScheduleSourceKind kind = ScheduleSourceKind.Show, Guid? id = null)
    {
        var entry = new EngineEntry(id ?? NewId(), block.Id, Entries.Count(e => e.BlockId == block.Id), kind, order, mode, count,
            durationMinutes, fixedStart, minRepeatDistance, customTitle, keepTogether);
        Entries.Add(entry);
        Sources[entry.Id] = [.. source];
        foreach (var item in Sources[entry.Id])
            _catalog.TryAdd(item.ItemId, item);
        return entry;
    }

    public static SourceItem Movie(string title, double minutes, DateTimeOffset? createdAt = null) =>
        new(NewId(), NewId(), TestKinds.Movie, ItemKindRole.Standalone, null, null, null, title, null, (long)(minutes * 60_000), createdAt ?? Monday.AddYears(-1), []);

    public static SourceItem Episode(Guid showId, int season, int episode, string title, double minutes, DateTimeOffset? createdAt = null,
        Guid? id = null) =>
        new(id ?? NewId(), NewId(), TestKinds.Episode, ItemKindRole.SeriesEntry, showId, season, episode, title, "Show", (long)(minutes * 60_000),
            createdAt ?? Monday.AddYears(-1), []);

    /// <summary>The item leaves every source (owner limit, file missing) but still exists, so it can be <c>LastContent</c>.</summary>
    public void RemoveFromSources(SourceItem item)
    {
        foreach (var source in Sources.Values)
            source.RemoveAll(i => i.ItemId == item.ItemId);
    }

    public static SourceItem Clip(string title, double seconds) =>
        new(NewId(), NewId(), TestKinds.Clip, ItemKindRole.Standalone, null, null, null, title, null, (long)(seconds * 1000), Monday.AddYears(-1), []);

    public static FillerRule Rule(FillerRole role, double clipSeconds, int clipCount = 1, FillerCondition condition = FillerCondition.Always,
        int? intervalMinutes = null, int minSpacingMinutes = 8, string? name = null) =>
        new(role, NewId(), condition, role == FillerRole.MidRoll ? MidRollMode.Interval : null, intervalMinutes, minSpacingMinutes,
            clipCount, FillerOrder.Chronological,
            [Clip($"{name ?? role.ToString()} A", clipSeconds), Clip($"{name ?? role.ToString()} B", clipSeconds)]);

    public EngineOutput Extend(DateTimeOffset until)
    {
        var output = Engine.Build(Input(until, Positions));
        Programs.AddRange(output.Programs);
        Positions = new Dictionary<Guid, EntryPosition>(output.Positions);
        Counters = output.Counters;
        return output;
    }

    /// <summary>Extends in steps of <paramref name="step"/>, each run with the window <c>now + horizon</c>.</summary>
    public void ExtendStepwise(DateTimeOffset from, DateTimeOffset until, TimeSpan step, TimeSpan horizon)
    {
        for (var now = from; now <= until; now += step)
            Extend(now + horizon < until ? now + horizon : until);
    }

    /// <summary>
    /// Keeps every program up to the end of the program running at <paramref name="at"/> (a running item-less fallback is
    /// cut at <paramref name="at"/>), rewinds the positions by the lost units and builds up to <paramref name="until"/>.
    /// </summary>
    public void RebuildFrom(DateTimeOffset at, DateTimeOffset until)
    {
        var running = Programs.FindIndex(p => p.StartsAt <= at && at < p.EndsAt);
        Assert.True(running >= 0, "a program runs at the rebuild point");
        var kept = Programs.Take(running + 1).ToList();
        var deleted = Programs.Skip(running + 1).ToList();
        if (kept[^1] is { ItemId: null, Role: ProgramRole.Fallback } itemLess)
        {
            kept.RemoveAt(kept.Count - 1);
            if (at > itemLess.StartsAt)
                kept.Add(itemLess with { EndsAt = at });
        }
        Programs = kept;
        var input = Input(until, Positions);
        Positions = new Dictionary<Guid, EntryPosition>(ScheduleEngine.Rewind(input, ScheduleEngine.LostUnits(input, deleted)));
        Extend(until);
    }

    /// <summary>Removes an entry as a schedule edit does; the kept programs lose their entry id (FK SET NULL).</summary>
    public void DeleteEntry(EngineEntry entry)
    {
        Entries.Remove(entry);
        Sources.Remove(entry.Id);
        Positions.Remove(entry.Id);
        Programs = [.. Programs.Select(p => p.EntryId == entry.Id ? p with { EntryId = null } : p)];
    }

    /// <summary>Purges an item: programs keep their times but lose item and version (FK SET NULL), sources lose it.</summary>
    public void Purge(SourceItem item)
    {
        foreach (var source in Sources.Values)
            source.RemoveAll(i => i.ItemId == item.ItemId);
        _catalog.Remove(item.ItemId);
        Programs = [.. Programs.Select(p => p.ItemId == item.ItemId ? p with { ItemId = null, VersionId = null } : p)];
    }

    public EngineInput Input(DateTimeOffset until, IReadOnlyDictionary<Guid, EntryPosition> positions) =>
        new(Channel, [.. Blocks], [.. Entries],
            Sources.ToDictionary(s => s.Key, s => (IReadOnlyList<SourceItem>)[.. s.Value]),
            new Dictionary<Guid, EntryPosition>(positions), [.. ChannelFillers],
            BlockFillers.ToDictionary(b => b.Key, b => (IReadOnlyList<FillerRule>)[.. b.Value]),
            Resume(), until, MaxPrograms);

    public List<Guid?> ContentItems() =>
        [.. Programs.Where(p => p.Role == ProgramRole.Content).GroupBy(p => p.GroupId).Select(g => g.First().ItemId)];

    /// <summary>
    /// Programs overlapping <c>[from, to)</c> as <c>"HH:mm-HH:mm Role Title"</c>; consecutive padding programs of one role
    /// fold into one line with their count (<c>"Tail x35"</c>).
    /// </summary>
    public List<string> Summary(DateTimeOffset from, DateTimeOffset to)
    {
        var lines = new List<string>();
        var selected = Programs.Where(p => p.EndsAt > from && p.StartsAt < to).ToList();
        for (var i = 0; i < selected.Count; i++)
        {
            var program = selected[i];
            if (program.Role is ProgramRole.Tail or ProgramRole.Fallback)
            {
                var run = 1;
                while (i + run < selected.Count && selected[i + run].Role == program.Role
                    && (selected[i + run].ItemId is null) == (program.ItemId is null))
                    run++;
                var end = selected[i + run - 1].EndsAt;
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{program.StartsAt:HH:mm}-{end:HH:mm} {program.Role}{(program.ItemId is null ? " (no item)" : "")} x{run}"));
                i += run - 1;
                continue;
            }
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{program.StartsAt:HH:mm}-{program.EndsAt:HH:mm} {program.Role} {program.Title}"));
        }
        return lines;
    }

    /// <summary>Equal program lists; on a difference the message names the first differing program of each side.</summary>
    public static void AssertSamePrograms(IReadOnlyList<EngineProgram> expected, IReadOnlyList<EngineProgram> actual)
    {
        var count = Math.Min(expected.Count, actual.Count);
        for (var i = 0; i < count; i++)
        {
            if (expected[i] != actual[i])
                Assert.Fail($"program {i} differs:\nexpected {expected[i]}\nactual   {actual[i]}");
        }
        Assert.Equal(expected.Count, actual.Count);
    }

    /// <summary>Contiguous from the epoch, positive lengths, whole milliseconds, one group id per run of programs.</summary>
    public void AssertTimeline()
    {
        Assert.NotEmpty(Programs);
        Assert.Equal(Channel.Epoch, Programs[0].StartsAt);
        for (var i = 0; i < Programs.Count; i++)
        {
            var program = Programs[i];
            Assert.True(program.EndsAt > program.StartsAt, $"program {i} has a positive length");
            Assert.Equal(0, program.StartsAt.UtcTicks % TimeSpan.TicksPerMillisecond);
            Assert.Equal(0, program.EndsAt.UtcTicks % TimeSpan.TicksPerMillisecond);
            Assert.Equal(TimeSpan.Zero, program.StartsAt.Offset);
            if (i > 0)
            {
                Assert.Equal(Programs[i - 1].EndsAt, program.StartsAt);
                Assert.True(program.GroupId >= Programs[i - 1].GroupId, $"group ids grow at program {i}");
            }
        }
    }

    private ResumeState Resume()
    {
        if (Programs.Count == 0)
            return new ResumeState(Channel.Epoch, 1, [], [], new Dictionary<Guid, IReadOnlyList<Guid>>(), null);
        var last = Programs[^1];
        var kept = Programs.Where(p => p.GroupId == last.GroupId).ToList();
        var occurrenceStart = Engine.OccurrenceStart(Channel, Blocks, kept[0].StartsAt);
        var firstGroup = Programs.First(p => p.EndsAt > occurrenceStart).GroupId;
        var recent = Entries.Where(e => e.Order == ScheduleOrder.Random).ToDictionary(e => e.Id,
            e => (IReadOnlyList<Guid>)[.. Programs.Where(p => p.EntryId == e.Id && p is { Role: ProgramRole.Content, ItemId: not null })
                .GroupBy(p => p.GroupId).Select(g => g.First().ItemId!.Value)]);
        var lastContent = Programs.LastOrDefault(p => p.Role == ProgramRole.Content) is { ItemId: { } itemId }
            ? _catalog.GetValueOrDefault(itemId)
            : null;
        return new ResumeState(last.EndsAt, Programs.Max(p => p.GroupId) + 1, kept,
            [.. Programs.Where(p => p.GroupId >= firstGroup)], recent, lastContent);
    }
}
