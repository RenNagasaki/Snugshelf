using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

/// <summary>
/// One <see cref="ScheduleEngine.Build"/> call. The walk alternates two steps: decide the next group (entry, unit and
/// start, without emitting), then emit the open group's post-roll (its condition checked against the chosen content),
/// the padding up to the next group and the next group's layout up to its last content segment. Every decision is a
/// function of the open group and the stored positions, so a run resumed after any kept program repeats it exactly.
/// </summary>
internal sealed partial class EngineRun
{
    private readonly EngineInput _input;

    private readonly IFillerPlanner _planner;

    private readonly ScheduleCalendar _calendar;

    private readonly OccurrenceTimeline _timeline;

    private readonly Dictionary<Guid, EngineEntry> _entries;

    private readonly Dictionary<Guid, IReadOnlyList<EngineEntry>> _entriesByBlock;

    private readonly Dictionary<Guid, EntrySequencer> _sequencers;

    private readonly Dictionary<Guid, SourceItem> _itemsById = [];

    private readonly Dictionary<Guid, EntryPosition> _positions = [];

    private readonly Dictionary<Guid, List<Guid>> _recent = [];

    private readonly List<EngineProgram> _programs = [];

    private readonly long _skipped;

    private long _nextGroupId;

    private bool _capped;

    private bool _stopped;

    private DateTimeOffset _cursor;

    private SourceItem? _lastContent;

    private Group? _open;

    private Walk _walk = null!;

    public EngineRun(EngineInput input, IFillerPlanner planner, ScheduleCalendar calendar)
    {
        _input = input;
        _planner = planner;
        _calendar = calendar;
        _timeline = new OccurrenceTimeline(calendar, input.Channel, input.Blocks);
        _entries = input.Entries.ToDictionary(e => e.Id);
        _entriesByBlock = input.Entries.GroupBy(e => e.BlockId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<EngineEntry>)[.. g.OrderBy(e => e.Index)]);
        _sequencers = Sequencers(input, out _skipped);
        foreach (var item in input.Sources.Values.SelectMany(s => s))
            _itemsById.TryAdd(item.ItemId, item);
        if (input.Resume.LastContent is { } last)
            _itemsById.TryAdd(last.ItemId, last);
        foreach (var (entryId, position) in input.Positions)
        {
            if (_entries.ContainsKey(entryId))
                _positions[entryId] = position;
        }
        foreach (var (entryId, recent) in input.Resume.RecentContentPerEntry)
            _recent[entryId] = [.. recent];
    }

    private EngineChannel Channel => _input.Channel;

    public EngineOutput Execute()
    {
        Start();
        while (!_stopped)
            Advance();
        var counters = new Dictionary<string, long>
        {
            [EngineCounters.Skipped] = _skipped,
            [EngineCounters.Capped] = _capped ? 1 : 0,
        };
        return new EngineOutput(_programs, _positions, counters);
    }

    /// <summary>The sequencers of every entry over its items of at least 1 s; shorter ones are counted as skipped.</summary>
    internal static Dictionary<Guid, EntrySequencer> Sequencers(EngineInput input, out long skipped)
    {
        var result = new Dictionary<Guid, EntrySequencer>();
        var tooShort = new HashSet<Guid>();
        foreach (var entry in input.Entries)
        {
            var items = input.Sources.TryGetValue(entry.Id, out var source) ? source : [];
            foreach (var item in items.Where(i => i.RuntimeMs < 1000))
                tooShort.Add(item.ItemId);
            result[entry.Id] = new EntrySequencer(input.Channel.Seed, entry, [.. items.Where(i => i.RuntimeMs >= 1000)]);
        }
        skipped = tooShort.Count;
        return result;
    }

    private void Advance()
    {
        if (_cursor >= _input.Until)
        {
            _stopped = true;
            return;
        }
        var decision = Decide();
        if (!EmitPostRoll(decision.Next is { } chosen ? chosen.Unit.Items[chosen.Part] : null))
            return;
        if (decision.Next is not { } next)
        {
            if (FillGap(decision.Empties, decision.PadUntil))
                _walk = Walk.Enter(_open!.Occurrence, _open.Start);
            return;
        }
        var start = StartOf(next);
        if (!next.Continuation && start >= next.Occurrence.End)
        {
            // Only after an edit or a late resume: the decided occurrence is already over, decide anew from here.
            decision = Decide(Walk.Enter(_timeline.At(_cursor), _cursor), _cursor, overrun: false);
            if (decision.Next is not { } fresh)
            {
                if (FillGap(decision.Empties, decision.PadUntil))
                    _walk = Walk.Enter(_open!.Occurrence, _open.Start);
                return;
            }
            next = fresh;
            start = StartOf(next);
        }
        if (FillGap(decision.Empties, start))
            PlaceGroup(next, start);
    }

    /// <summary>
    /// Where the next group starts: at its target (fixed start, block start, end of a duration window) when that is not
    /// passed yet, at the end of the running group when real content overran the target, else at the next round start
    /// after the free point (the free point itself without round starts).
    /// </summary>
    private DateTimeOffset StartOf(Placement next)
    {
        if (next.Continuation)
            return _cursor;
        var open = _open;
        var contentOpen = open is { IsContentGroup: true };
        var free = contentOpen ? open!.FreeAt : _cursor;
        var from = Later(free, _cursor);
        return StartFor(next.Target, from, contentOpen && free >= _cursor);
    }

    private DateTimeOffset StartFor(DateTimeOffset? target, DateTimeOffset free, bool overrun)
    {
        if (target is { } t)
        {
            if (t >= free)
                return t;
            if (overrun)
                return free;
        }
        return _timeline.Snap(free);
    }

    private bool EmitPostRoll(SourceItem? next)
    {
        if (_open is not { IsContentGroup: true, Content: { } content, PostRoll: PostRollState.Pending } group)
            return true;
        group.PostRoll = PostRollState.Done;
        var programs = _planner.PostRoll(group.Context with { KeptPrograms = group.Programs }, content, next, _cursor);
        foreach (var program in programs)
        {
            if (!Emit(group, program, checkUntil: true))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Fills <c>[cursor, to)</c>: the open group pads up to the first empty occurrence (or <paramref name="to"/>), every
    /// empty occurrence gets a padding-only group of its own from its start (its id is taken even when the open group
    /// overran it), and the last owner pads up to <paramref name="to"/>.
    /// </summary>
    private bool FillGap(IReadOnlyList<BlockOccurrence> empties, DateTimeOffset to)
    {
        var owner = _open;
        foreach (var empty in empties)
        {
            var id = _nextGroupId++;
            if (owner is not null && empty.Start < _cursor)
                continue;
            if (owner is not null && !Pad(owner, _cursor, empty.Start))
                return false;
            owner = PaddingGroup(id, empty, owner is null ? _cursor : empty.Start);
            _open = owner;
        }
        if (owner is null)
        {
            if (_cursor >= to)
                return true;
            owner = PaddingGroup(_nextGroupId++, _timeline.At(_cursor), _cursor);
            _open = owner;
        }
        return Pad(owner, _cursor, to);
    }

    private bool Pad(Group owner, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
            return true;
        owner.PostRoll = PostRollState.Done;
        var programs = _planner.Pad(owner.Context with { KeptPrograms = owner.Programs }, from, to);
        foreach (var program in programs)
        {
            if (!Emit(owner, program, checkUntil: true))
                return false;
        }
        return true;
    }

    private void PlaceGroup(Placement next, DateTimeOffset start)
    {
        if (start >= _input.Until)
        {
            _stopped = true;
            return;
        }
        var content = next.Unit.Items[next.Part];
        var id = _nextGroupId++;
        var context = new GroupContext(Channel, FillerSet.For(_input, next.Entry.BlockId), id, start,
            start == next.Occurrence.Start, _timeline.IsRoundStart(start), _lastContent, []);
        var group = new Group(id, next.Occurrence, start, context, isContentGroup: true)
        {
            Entry = next.Entry,
            EntryId = next.Entry.Id,
            Content = content,
            Unit = next.Unit,
            Part = next.Part,
            Pick = next.Pick,
        };
        var layout = _planner.Layout(context, content);
        group.WorstPostRollMs = layout.PostRollLengthMs;
        _open = group;
        _walk = next.WalkAfter;
        _walk.LastGroupStart = start;
        if (next.NewPass)
            _walk.Limit = next.Entry.PlayMode == SchedulePlayMode.Duration ? start.AddMilliseconds(DurationMs(next.Entry)) : next.FloodLimit;
        foreach (var program in layout.Programs)
        {
            if (!Emit(group, program, checkUntil: false))
                return;
        }
        group.ContentEnd = _cursor;
    }

    private Group PaddingGroup(long id, BlockOccurrence occurrence, DateTimeOffset start) =>
        new(id, occurrence, start, new GroupContext(Channel, FillerSet.For(_input, occurrence.Block.Id), id, start,
            start == occurrence.Start, _timeline.IsRoundStart(start), _lastContent, []), isContentGroup: false)
        {
            PostRoll = PostRollState.Done,
        };

    private bool Emit(Group group, EngineProgram program, bool checkUntil)
    {
        if (checkUntil && program.StartsAt >= _input.Until)
        {
            _stopped = true;
            return false;
        }
        if (_programs.Count >= _input.MaxPrograms)
        {
            _capped = true;
            _stopped = true;
            return false;
        }
        var stamped = program with { GroupId = group.Id, EntryId = group.EntryId };
        if (stamped.Role == ProgramRole.Content && group.Entry?.CustomTitle is { Length: > 0 } custom)
            stamped = stamped with { Title = custom };
        _programs.Add(stamped);
        group.Programs.Add(stamped);
        _cursor = stamped.EndsAt;
        if (stamped.Role == ProgramRole.Content && !group.Committed)
            Commit(group, stamped);
        return true;
    }

    /// <summary>The position change of a unit and the random history count from its first materialized content program.</summary>
    private void Commit(Group group, EngineProgram first)
    {
        group.Committed = true;
        if (group.Content is null)
            return;
        _lastContent = group.Content;
        if (group.Entry is not { } entry)
            return;
        if (group.Pick is { } pick)
            _positions[entry.Id] = pick.NewRound ? pick.After with { RoundStartedAt = first.StartsAt } : pick.After;
        if (entry.Order == ScheduleOrder.Random)
            Recent(entry.Id).Add(group.Content.ItemId);
    }

    private EntryPosition? Position(Guid entryId) => _positions.GetValueOrDefault(entryId);

    private List<Guid> Recent(Guid entryId)
    {
        if (!_recent.TryGetValue(entryId, out var list))
            _recent[entryId] = list = [];
        return list;
    }

    private IReadOnlyList<EngineEntry> EntriesOf(EngineBlock block) => _entriesByBlock.GetValueOrDefault(block.Id) ?? [];

    private static long DurationMs(EngineEntry entry) => (entry.DurationMinutes ?? 0) * 60_000L;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset b) => a is { } value && value > b ? value : b;

    private enum PostRollState
    {
        Pending,
        Done,
    }

    /// <summary>
    /// A group of the walk: a content group (content item, possibly vanished entry) or a padding-only group.
    /// <see cref="Programs"/> holds its kept and emitted programs; the planner continues from them.
    /// </summary>
    private sealed class Group(long id, BlockOccurrence occurrence, DateTimeOffset start, GroupContext context, bool isContentGroup)
    {
        public long Id { get; } = id;

        public BlockOccurrence Occurrence { get; } = occurrence;

        public DateTimeOffset Start { get; } = start;

        public GroupContext Context { get; } = context;

        public bool IsContentGroup { get; } = isContentGroup;

        /// <summary>The entry while it still belongs to the occurrence's block (drives passes and positions).</summary>
        public EngineEntry? Entry { get; init; }

        public Guid? EntryId { get; init; }

        public SourceItem? Content { get; set; }

        public ContentUnit? Unit { get; set; }

        public int Part { get; set; }

        public SequencerPick? Pick { get; set; }

        public bool Committed { get; set; }

        public List<EngineProgram> Programs { get; } = [];

        public DateTimeOffset ContentEnd { get; set; }

        public long WorstPostRollMs { get; set; }

        public PostRollState PostRoll { get; set; }

        /// <summary>Where the next group may start at the earliest: after the post-roll that played, else after the content.</summary>
        public DateTimeOffset FreeAt =>
            Programs.LastOrDefault(p => p.Role == ProgramRole.PostRoll) is { } postRoll && postRoll.StartsAt >= ContentEnd
                ? postRoll.EndsAt
                : ContentEnd;

        /// <summary>The latest instant the next group's decision assumes: content end plus the post-roll as if it played.</summary>
        public DateTimeOffset WorstFreeAt => ContentEnd.AddMilliseconds(WorstPostRollMs);
    }

    /// <summary>The pass state inside one occurrence: which entry plays, how far its pass is, and where the next may start.</summary>
    private sealed class Walk
    {
        public required BlockOccurrence Occurrence { get; set; }

        /// <summary>Inclusive reference for fixed starts and flood limits while no group of this occurrence exists.</summary>
        public required DateTimeOffset FixedFrom { get; set; }

        /// <summary>The decision instant while no content group is open (fresh start or padding-only group).</summary>
        public required DateTimeOffset EntryAt { get; set; }

        public int Pointer { get; set; } = -1;

        public bool PassOpen { get; set; }

        public int UnitsInPass { get; set; }

        /// <summary>End of the running pass: the duration window, or the flood limit.</summary>
        public DateTimeOffset? Limit { get; set; }

        public DateTimeOffset? PadTarget { get; set; }

        public DateTimeOffset? LastGroupStart { get; set; }

        public static Walk Enter(BlockOccurrence occurrence, DateTimeOffset at) =>
            new() { Occurrence = occurrence, FixedFrom = Later(at, occurrence.Start), EntryAt = Later(at, occurrence.Start) };

        public Walk Clone() => (Walk)MemberwiseClone();
    }

    private sealed record Placement(
        BlockOccurrence Occurrence,
        EngineEntry Entry,
        ContentUnit Unit,
        int Part,
        SequencerPick? Pick,
        DateTimeOffset? Target,
        Walk WalkAfter,
        bool NewPass,
        bool Continuation,
        DateTimeOffset? FloodLimit);

    /// <summary>The next group, the empty occurrences before it, or (no content within the search horizon) where padding ends.</summary>
    private sealed record Decision(Placement? Next, IReadOnlyList<BlockOccurrence> Empties, DateTimeOffset PadUntil);
}
