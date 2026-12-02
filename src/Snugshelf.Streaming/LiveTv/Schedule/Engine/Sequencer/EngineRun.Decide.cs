using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

internal sealed partial class EngineRun
{
    /// <summary>A weekly schedule repeats within 8 days; without content in this span the walk pads and decides again.</summary>
    private static readonly TimeSpan SearchHorizon = TimeSpan.FromDays(15);

    /// <summary>
    /// The next group from the open group's state. Decisions use the worst-case free point (content end plus the post-roll
    /// as if it played), never the resume instant, so a resumed run decides exactly like the one-shot run did.
    /// </summary>
    private Decision Decide()
    {
        if (_open is { IsContentGroup: true, Entry: { } entry, Unit: { } unit, Content: not null } open
            && open.Part + 1 < unit.Items.Count)
        {
            var walk = _walk.Clone();
            return new Decision(new Placement(open.Occurrence, entry, unit, open.Part + 1, null, null, walk,
                NewPass: false, Continuation: true, FloodLimit: null), [], default);
        }
        return _open is { IsContentGroup: true } content
            ? Decide(_walk.Clone(), content.WorstFreeAt, overrun: true)
            : Decide(_walk.Clone(), _walk.EntryAt, overrun: false);
    }

    private Decision Decide(Walk walk, DateTimeOffset free, bool overrun)
    {
        var empties = new List<BlockOccurrence>();
        var horizon = free + SearchHorizon;
        var owned = _open is not null;
        var first = true;
        while (true)
        {
            var emptiesBefore = empties.Count;
            var found = FindIn(walk, free, overrun, start => GroupIdFor(start, emptiesBefore));
            if (found is not null)
                return new Decision(found, empties, default);
            if (!first || !owned)
                empties.Add(walk.Occurrence);
            first = false;
            var next = _timeline.After(walk.Occurrence);
            if (next.Start >= horizon)
                return new Decision(null, empties, next.Start);
            walk = Walk.Enter(next, next.Start);
        }
    }

    /// <summary>The id the next group gets: after the padding-only groups of the empty occurrences before it.</summary>
    private long GroupIdFor(DateTimeOffset start, int empties) =>
        _nextGroupId + empties + (_open is null && empties == 0 && _cursor < start ? 1 : 0);

    /// <summary>The next group inside <c>walk.Occurrence</c>, or null when the occurrence has no more content to start.</summary>
    private Placement? FindIn(Walk walk, DateTimeOffset free, bool overrun, Func<DateTimeOffset, long> groupIdFor)
    {
        var occurrence = walk.Occurrence;
        var entries = EntriesOf(occurrence.Block);
        if (entries.Count == 0)
            return null;
        if (walk.PassOpen)
        {
            var continued = ContinuePass(walk, entries, free, groupIdFor, out var exhausted);
            if (continued is not null || exhausted)
                return continued;
            walk.PassOpen = false;
        }
        var idle = 0;
        while (idle < entries.Count)
        {
            walk.Pointer = (walk.Pointer + 1) % entries.Count;
            var entry = entries[walk.Pointer];
            var sequencer = _sequencers[entry.Id];
            if (sequencer.IsEmpty || (entry.PlayMode == SchedulePlayMode.Duration && DurationMs(entry) <= 0))
            {
                idle++;
                continue;
            }
            var target = walk.PadTarget;
            if (walk.LastGroupStart is null)
                target = Later(target, occurrence.Start);
            if (entry.FixedStartLocal is { } fixedLocal)
            {
                var from = walk.LastGroupStart is { } last ? last.AddMilliseconds(1) : walk.FixedFrom;
                if (_calendar.NextFixedStart(Channel.Zone, occurrence, fixedLocal, from) is not { } fixedStart)
                {
                    idle++;
                    continue;
                }
                target = Later(target, fixedStart);
            }
            var candidate = StartFor(target, free, overrun);
            if (candidate >= occurrence.End)
                return null;
            if (sequencer.Next(Position(entry.Id), Recent(entry.Id), candidate) is not { } pick)
            {
                idle++;
                continue;
            }
            switch (entry.PlayMode)
            {
                case SchedulePlayMode.Duration:
                    var window = DurationMs(entry);
                    if (WorstLength(occurrence, entry, pick.Unit, candidate, groupIdFor(candidate)) <= window)
                        return NewPass(walk, entry, pick, target, floodLimit: null);
                    walk.PadTarget = candidate.AddMilliseconds(window);
                    idle = 0;
                    continue;
                case SchedulePlayMode.Flood:
                    var limit = FloodLimit(occurrence, entries, entry, walk.LastGroupStart, walk.FixedFrom);
                    var length = WorstLength(occurrence, entry, pick.Unit, candidate, groupIdFor(candidate));
                    if (candidate.AddMilliseconds(length) <= limit)
                        return NewPass(walk, entry, pick, target, limit);
                    if (limit > candidate)
                    {
                        walk.PadTarget = limit;
                        idle = 0;
                    }
                    else
                    {
                        idle++;
                    }
                    continue;
                default:
                    return NewPass(walk, entry, pick, target, floodLimit: null);
            }
        }
        return null;
    }

    /// <summary>The next unit of the running pass, or null when the pass is done (<paramref name="exhausted"/>: the occurrence is over).</summary>
    private Placement? ContinuePass(Walk walk, IReadOnlyList<EngineEntry> entries, DateTimeOffset free,
        Func<DateTimeOffset, long> groupIdFor, out bool exhausted)
    {
        exhausted = false;
        var entry = entries[walk.Pointer];
        if (entry.PlayMode == SchedulePlayMode.One
            || (entry.PlayMode == SchedulePlayMode.Count && walk.UnitsInPass >= Math.Max(1, entry.Count ?? 1)))
            return null;
        var candidate = _timeline.Snap(free);
        if (candidate >= walk.Occurrence.End)
        {
            exhausted = true;
            return null;
        }
        if (_sequencers[entry.Id].Next(Position(entry.Id), Recent(entry.Id), candidate) is not { } pick)
            return null;
        if (entry.PlayMode is SchedulePlayMode.Duration or SchedulePlayMode.Flood)
        {
            var limit = walk.Limit ?? walk.Occurrence.End;
            var length = WorstLength(walk.Occurrence, entry, pick.Unit, candidate, groupIdFor(candidate));
            if (candidate.AddMilliseconds(length) > limit)
            {
                walk.PadTarget = limit;
                return null;
            }
        }
        var after = walk.Clone();
        after.UnitsInPass++;
        after.PadTarget = null;
        return new Placement(walk.Occurrence, entry, pick.Unit, 0, pick, null, after, NewPass: false, Continuation: false, FloodLimit: null);
    }

    private static Placement NewPass(Walk walk, EngineEntry entry, SequencerPick pick, DateTimeOffset? target, DateTimeOffset? floodLimit)
    {
        var after = walk.Clone();
        after.PassOpen = true;
        after.UnitsInPass = 1;
        after.PadTarget = null;
        return new Placement(walk.Occurrence, entry, pick.Unit, 0, pick, target, after, NewPass: true, Continuation: false, floodLimit);
    }

    /// <summary>
    /// The length a unit takes from <paramref name="start"/> if every post-roll played (fit rule): ident, pre-roll,
    /// content with mid-rolls and post-roll of each of its groups.
    /// </summary>
    private long WorstLength(BlockOccurrence occurrence, EngineEntry entry, ContentUnit unit, DateTimeOffset start, long groupId)
    {
        var fillers = FillerSet.For(_input, entry.BlockId);
        var previous = _lastContent;
        var time = start;
        var total = 0L;
        foreach (var item in unit.Items)
        {
            var context = new GroupContext(Channel, fillers, groupId++, time, time == occurrence.Start,
                _timeline.IsRoundStart(time), previous, []);
            var layout = _planner.Layout(context, item);
            var length = layout.LengthMs + layout.PostRollLengthMs;
            total += length;
            time = time.AddMilliseconds(length);
            previous = item;
        }
        return total;
    }

    /// <summary>
    /// A flood stops before the next fixed start of another entry of the block after the group before it (or the
    /// occurrence's reference instant), else at the end of the occurrence.
    /// </summary>
    private DateTimeOffset FloodLimit(BlockOccurrence occurrence, IReadOnlyList<EngineEntry> entries, EngineEntry flood,
        DateTimeOffset? lastGroupStart, DateTimeOffset fixedFrom)
    {
        var from = lastGroupStart is { } last ? last.AddMilliseconds(1) : fixedFrom;
        var limit = occurrence.End;
        foreach (var other in entries)
        {
            if (other.Id == flood.Id || other.FixedStartLocal is not { } fixedLocal)
                continue;
            if (_calendar.NextFixedStart(Channel.Zone, occurrence, fixedLocal, from) is { } start && start < limit)
                limit = start;
        }
        return limit;
    }
}
