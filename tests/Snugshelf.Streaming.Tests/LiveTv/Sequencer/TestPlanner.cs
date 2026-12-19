using Snugshelf.Core.Entities;
using Snugshelf.Streaming.LiveTv.Schedule.Engine;

namespace Snugshelf.Streaming.Tests.LiveTv.Sequencer;

/// <summary>
/// A filler planner double with the contract of <see cref="IFillerPlanner"/>: clips of each rule in turn from
/// <c>(GroupId + pick)</c>, so a wrong group id or pick number changes the result; mid-rolls every <c>IntervalMinutes</c>
/// with the spacing rule; padding with <c>Tail</c> clips while they fit, then a looped <c>Fallback</c> clip, then item-less
/// programs on the grid. Layout and post-roll follow the suffix rule (the one-shot layout minus the kept programs).
/// </summary>
internal sealed class TestPlanner(ScheduleCalendar calendar) : IFillerPlanner
{
    public GroupLayout Layout(GroupContext context, SourceItem content)
    {
        var kept = context.KeptPrograms;
        var rest = new List<EngineProgram>();
        switch (kept.Count == 0 ? (ProgramRole?)null : kept[^1].Role)
        {
            case null:
                var prefixEnd = Prefix(rest, context, content);
                Body(rest, context, content, prefixEnd, 0, 0, 0);
                break;
            case ProgramRole.Ident or ProgramRole.PreRoll:
                var prefix = new List<EngineProgram>();
                Prefix(prefix, context, content);
                rest.AddRange(prefix.Skip(kept.Count));
                Body(rest, context, content, rest.Count > 0 ? rest[^1].EndsAt : kept[^1].EndsAt, 0, 0, 0);
                break;
            case ProgramRole.Content when kept[^1].ItemId is not null:
                Body(rest, context, content, kept[^1].EndsAt, kept[^1].OutMs, 0, kept.Count(p => p.Role == ProgramRole.MidRoll));
                break;
            case ProgramRole.MidRoll:
                var segment = kept.Count - 1;
                while (segment >= 0 && kept[segment].Role != ProgramRole.Content)
                    segment--;
                Body(rest, context, content, kept[^1].EndsAt, segment < 0 ? 0 : kept[segment].OutMs, kept.Count - 1 - segment,
                    kept.Count(p => p.Role == ProgramRole.MidRoll));
                break;
        }
        var length = kept.Concat(rest).Where(p => IsLayout(p.Role)).Sum(Length);
        return new GroupLayout(rest, length, PostRollLength(context));
    }

    public IReadOnlyList<EngineProgram> PostRoll(GroupContext context, SourceItem content, SourceItem? nextContent, DateTimeOffset start)
    {
        var rule = context.Fillers[FillerRole.PostRoll];
        var kept = context.KeptPrograms;
        if (rule is null || kept.Any(p => p.Role is ProgramRole.Tail or ProgramRole.Fallback))
            return [];
        var done = kept.Count(p => p.Role == ProgramRole.PostRoll);
        if (done == 0 && !Holds(rule.Condition, content, nextContent))
            return [];
        var programs = new List<EngineProgram>();
        var time = start;
        for (var pick = done; pick < rule.ClipCount; pick++)
            time = Add(programs, context, Pick(context, rule, pick), ProgramRole.PostRoll, time, null);
        return programs;
    }

    public IReadOnlyList<EngineProgram> Pad(GroupContext context, DateTimeOffset from, DateTimeOffset to)
    {
        var programs = new List<EngineProgram>();
        var time = from;
        if (context.Fillers[FillerRole.Tail] is { } tail)
        {
            for (var pick = context.KeptPrograms.Count(p => p.Role == ProgramRole.Tail); ; pick++)
            {
                var clip = Pick(context, tail, pick);
                if (clip.RuntimeMs > EngineTime.LengthMs(time, to))
                    break;
                time = Add(programs, context, clip, ProgramRole.Tail, time, null);
            }
        }
        if (context.Fillers[FillerRole.Fallback] is { } fallback)
        {
            var clip = Pick(context, fallback, 0);
            while (time < to)
                time = Add(programs, context, clip, ProgramRole.Fallback, time, Math.Min(clip.RuntimeMs, EngineTime.LengthMs(time, to)));
        }
        while (time < to)
        {
            var end = calendar.NextGridPoint(context.Channel.Zone, context.Channel.RoundStartMinutes, time);
            end = end < to ? end : to;
            programs.Add(new EngineProgram(time, end, null, null, 0, 0, ProgramRole.Fallback, null, context.GroupId, ""));
            time = end;
        }
        return programs;
    }

    public static bool Holds(FillerCondition condition, SourceItem? previous, SourceItem? current)
    {
        if (condition == FillerCondition.Always || previous is null || current is null)
            return true;
        if (condition == FillerCondition.KindChange)
            return previous.Kind != current.Kind;
        return previous.ShowId is { } before && current.ShowId is { } after ? before != after : previous.ItemId != current.ItemId;
    }

    private DateTimeOffset Prefix(List<EngineProgram> programs, GroupContext context, SourceItem content)
    {
        var time = context.Start;
        if (context.Fillers[FillerRole.Ident] is { } ident
            && (context.AtBlockStart || (context.AtRoundStart && context.Channel.RoundStartMinutes is not null))
            && Holds(ident.Condition, context.PreviousContent, content))
        {
            for (var pick = 0; pick < ident.ClipCount; pick++)
                time = Add(programs, context, Pick(context, ident, pick), ProgramRole.Ident, time, null);
        }
        if (context.Fillers[FillerRole.PreRoll] is { } preRoll && Holds(preRoll.Condition, context.PreviousContent, content))
        {
            for (var pick = 0; pick < preRoll.ClipCount; pick++)
                time = Add(programs, context, Pick(context, preRoll, pick), ProgramRole.PreRoll, time, null);
        }
        return time;
    }

    /// <summary>Content from <paramref name="fromMs"/>: the rest of the break there, then segments split by breaks with their clips.</summary>
    private static void Body(List<EngineProgram> programs, GroupContext context, SourceItem content, DateTimeOffset time,
        long fromMs, int doneInBreak, int midPick)
    {
        if (fromMs >= content.RuntimeMs)
            return;
        var midRoll = context.Fillers[FillerRole.MidRoll];
        var breaks = midRoll is { IntervalMinutes: > 0 } ? Breaks(midRoll, content.RuntimeMs) : [];
        if (fromMs > 0 && breaks.Contains(fromMs))
        {
            for (var clip = doneInBreak; clip < midRoll!.ClipCount; clip++)
                time = Add(programs, context, Pick(context, midRoll, midPick++), ProgramRole.MidRoll, time, null);
        }
        var inMs = fromMs;
        foreach (var at in breaks.Where(b => b > fromMs).Append(content.RuntimeMs))
        {
            programs.Add(new EngineProgram(time, time.AddMilliseconds(at - inMs), content.ItemId, content.VersionId, inMs, at,
                ProgramRole.Content, null, context.GroupId, content.Title));
            time = time.AddMilliseconds(at - inMs);
            inMs = at;
            if (at == content.RuntimeMs)
                break;
            for (var clip = 0; clip < midRoll!.ClipCount; clip++)
                time = Add(programs, context, Pick(context, midRoll, midPick++), ProgramRole.MidRoll, time, null);
        }
    }

    private static List<long> Breaks(FillerRule rule, long runtime)
    {
        var step = rule.IntervalMinutes!.Value * 60_000L;
        var spacing = rule.MinSpacingMinutes * 60_000L;
        var result = new List<long>();
        var last = 0L;
        for (var at = step; at < runtime; at += step)
        {
            if (at - last >= spacing && runtime - at >= spacing)
            {
                result.Add(at);
                last = at;
            }
        }
        return result;
    }

    private static long PostRollLength(GroupContext context)
    {
        var rule = context.Fillers[FillerRole.PostRoll];
        if (rule is null)
            return 0;
        var length = 0L;
        for (var pick = 0; pick < rule.ClipCount; pick++)
            length += Pick(context, rule, pick).RuntimeMs;
        return length;
    }

    private static SourceItem Pick(GroupContext context, FillerRule rule, int pick) =>
        rule.Clips[(int)((context.GroupId + pick) % rule.Clips.Count)];

    private static DateTimeOffset Add(List<EngineProgram> programs, GroupContext context, SourceItem clip, ProgramRole role,
        DateTimeOffset start, long? lengthMs)
    {
        var length = lengthMs ?? clip.RuntimeMs;
        var end = start.AddMilliseconds(length);
        programs.Add(new EngineProgram(start, end, clip.ItemId, clip.VersionId, 0, length, role, null, context.GroupId, clip.Title));
        return end;
    }

    private static bool IsLayout(ProgramRole role) =>
        role is ProgramRole.Ident or ProgramRole.PreRoll or ProgramRole.Content or ProgramRole.MidRoll;

    private static long Length(EngineProgram program) => EngineTime.LengthMs(program.StartsAt, program.EndsAt);
}
