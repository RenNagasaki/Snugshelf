using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// The schedule engine (work package <c>m6-schedule</c> Scope "Engine"): pure, no database. <see cref="Build"/> walks the
/// block occurrences from <c>Resume.Start</c>, picks content per entry order and play mode, places each group through
/// <see cref="IFillerPlanner"/> and pads the gaps, until the stop rule or the program cap. The same inputs always give
/// the same programs, and a run resumed after any kept program continues exactly like a one-shot run.
/// </summary>
/// <remarks>
/// What the caller (the builder) passes in <see cref="ResumeState"/>:
/// <list type="bullet">
/// <item><c>KeptGroupPrograms</c>: every kept program of the group of the last kept program, in start order.</item>
/// <item><c>OccurrencePrograms</c>: every kept program of every role, whole groups, from the first program of the group
/// running at the start of the current occurrence (<see cref="OccurrenceStart"/> of <c>KeptGroupPrograms[0].StartsAt</c>);
/// group ids grow with time, so "every program with a <c>GroupId</c> at least that group's id" is exact. Earlier whole
/// groups are allowed. The pass of the running entry (units played, duration window, flood limit) is replayed from it.</item>
/// <item><c>RecentContentPerEntry</c>: per <c>Random</c> entry the content item ids of its newest groups, oldest first,
/// at least those of its newest <c>MinRepeatDistance</c> units (more is harmless).</item>
/// <item><c>NextGroupId</c>: the largest kept <c>GroupId</c> plus one.</item>
/// </list>
/// A unit's position change counts from its first materialized content program: <see cref="EngineOutput.Positions"/>
/// never includes a unit whose content was not written (a capped run), and <see cref="LostUnits"/> counts a deleted unit
/// exactly when its first content program was deleted. A missing position means the entry never played.
/// </remarks>
public sealed class ScheduleEngine(IFillerPlanner planner, ScheduleCalendar calendar)
{
    public EngineOutput Build(EngineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new EngineRun(input, planner, calendar).Execute();
    }

    /// <summary>
    /// The start of the block occurrence containing <paramref name="instant"/> (a channel without block days uses local
    /// days), for loading <see cref="ResumeState.OccurrencePrograms"/>.
    /// </summary>
    public DateTimeOffset OccurrenceStart(EngineChannel channel, IReadOnlyList<EngineBlock> blocks, DateTimeOffset instant)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(blocks);
        return new OccurrenceTimeline(calendar, channel, blocks).At(instant).Start;
    }

    /// <summary>
    /// Units lost per entry when <paramref name="deleted"/> programs are removed for <c>RebuildFrom</c>: a group counts when
    /// its first content program (in-point 0) is deleted and its item starts a unit (a continued multi-part unit whose
    /// first group is kept is not lost).
    /// </summary>
    public static IReadOnlyDictionary<Guid, int> LostUnits(EngineInput input, IEnumerable<EngineProgram> deleted)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(deleted);
        var sequencers = EngineRun.Sequencers(input, out _);
        var lost = new Dictionary<Guid, int>();
        foreach (var program in deleted.Where(p => p is { Role: ProgramRole.Content, InMs: 0, EntryId: not null }).DistinctBy(p => p.GroupId))
        {
            if (!sequencers.TryGetValue(program.EntryId!.Value, out var sequencer))
                continue;
            if (program.ItemId is { } itemId && !sequencer.StartsUnit(itemId))
                continue;
            lost[program.EntryId.Value] = lost.GetValueOrDefault(program.EntryId.Value) + 1;
        }
        return lost;
    }

    /// <summary>
    /// <see cref="EngineInput.Positions"/> moved back by the lost units (<c>RebuildFrom</c>). Crossing into round r-1
    /// restores <c>Round r-1</c> with the size of its current source and keeps round r's <c>RoundStartedAt</c>, so an item
    /// added between the two round starts may play once in the rewound part (documented).
    /// </summary>
    public static IReadOnlyDictionary<Guid, EntryPosition> Rewind(EngineInput input, IReadOnlyDictionary<Guid, int> lostUnitsPerEntry)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(lostUnitsPerEntry);
        var sequencers = EngineRun.Sequencers(input, out _);
        var result = new Dictionary<Guid, EntryPosition>(input.Positions);
        foreach (var (entryId, units) in lostUnitsPerEntry)
        {
            if (units > 0 && result.TryGetValue(entryId, out var position) && sequencers.TryGetValue(entryId, out var sequencer))
                result[entryId] = sequencer.Rewind(position, units);
        }
        return result;
    }
}
