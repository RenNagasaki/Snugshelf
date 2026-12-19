using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Fillers;

/// <summary>
/// The filler side of a group (plan <c>m6-schedule</c> T3): ident, pre-roll, content segments split by mid-rolls,
/// post-roll and padding. Pure; picks come from <see cref="ClipPicker"/>, pick numbers continue from the kept programs
/// of the group, so a continued group equals the one-shot layout (suffix rule, decision N-BLK-1). Programs carry
/// <c>EntryId</c> null and content programs the default title; the sequencer applies the entry and its custom title.
/// </summary>
public sealed class FillerPlanner(ScheduleCalendar calendar) : IFillerPlanner
{
    public GroupLayout Layout(GroupContext context, SourceItem content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        var kept = context.KeptPrograms;
        var ident = ActiveRule.Of(context.Fillers[FillerRole.Ident]);
        var preRoll = ActiveRule.Of(context.Fillers[FillerRole.PreRoll]);
        var midRoll = ActiveRule.Of(context.Fillers[FillerRole.MidRoll]);
        var breaks = midRoll is null ? [] : FillerRules.MidRollBreaks(midRoll.Rule, content);
        var writer = new Writer(context, kept.Count == 0 ? context.Start : kept[^1].EndsAt);

        switch (kept.Count == 0 ? (ProgramRole?)null : kept[^1].Role)
        {
            case null:
                if (ident is not null && IdentPlays(context, ident, content))
                    writer.Clips(ident, ident.Rule.ClipCount);
                PreRoll(context, writer, preRoll, content);
                writer.Content(content, 0, breaks, midRoll);
                break;
            case ProgramRole.Ident:
                writer.Clips(ident, (ident?.Rule.ClipCount ?? 0) - Count(kept, ProgramRole.Ident));
                PreRoll(context, writer, preRoll, content);
                writer.Content(content, 0, breaks, midRoll);
                break;
            case ProgramRole.PreRoll:
                writer.Clips(preRoll, (preRoll?.Rule.ClipCount ?? 0) - Count(kept, ProgramRole.PreRoll));
                writer.Content(content, 0, breaks, midRoll);
                break;
            case ProgramRole.Content when kept[^1].ItemId is not null:
                ContinueAfterSegment(writer, content, kept[^1].OutMs, breaks, midRoll, doneInBreak: 0);
                break;
            case ProgramRole.MidRoll:
                var segment = kept.Count - 1;
                while (segment >= 0 && kept[segment].Role != ProgramRole.Content)
                    segment--;
                ContinueAfterSegment(writer, content, segment < 0 ? 0 : kept[segment].OutMs, breaks, midRoll,
                    doneInBreak: kept.Count - 1 - segment);
                break;
        }

        var lengthMs = kept.Concat(writer.Programs)
            .Where(p => p.Role is ProgramRole.Ident or ProgramRole.PreRoll or ProgramRole.Content or ProgramRole.MidRoll)
            .Sum(p => EngineTime.LengthMs(p.StartsAt, p.EndsAt));
        return new GroupLayout(writer.Programs, lengthMs, PostRollLength(context));
    }

    public IReadOnlyList<EngineProgram> PostRoll(GroupContext context, SourceItem content, SourceItem? nextContent, DateTimeOffset start)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(content);
        var postRoll = ActiveRule.Of(context.Fillers[FillerRole.PostRoll]);
        var kept = context.KeptPrograms;
        if (postRoll is null || kept.Any(p => p.Role is ProgramRole.Tail or ProgramRole.Fallback))
            return [];
        var done = Count(kept, ProgramRole.PostRoll);
        if (done == 0 && !FillerRules.Holds(postRoll.Rule.Condition, content, nextContent))
            return [];
        var writer = new Writer(context, start);
        writer.Clips(postRoll, postRoll.Rule.ClipCount - done);
        return writer.Programs;
    }

    public IReadOnlyList<EngineProgram> Pad(GroupContext context, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (to <= from)
            return [];
        // A padding span resumed inside is recomputed from its original start, so the rest equals the one-shot span.
        var keptPadding = context.KeptPrograms.FirstOrDefault(p => p.Role is ProgramRole.Tail or ProgramRole.Fallback);
        if (keptPadding is not null && keptPadding.StartsAt < from)
        {
            var whole = Padding(context, new Writer(context, keptPadding.StartsAt, ignoreKept: true), to);
            if (whole.Any(p => p.EndsAt == from))
                return [.. whole.Where(p => p.StartsAt >= from)];
        }
        return Padding(context, new Writer(context, from), to);
    }

    private long PostRollLength(GroupContext context)
    {
        var postRoll = ActiveRule.Of(context.Fillers[FillerRole.PostRoll]);
        if (postRoll is null)
            return 0;
        var picker = new ClipPicker(context.Channel.Seed, context.GroupId);
        var length = 0L;
        for (var pick = 0; pick < postRoll.Rule.ClipCount; pick++)
            length += picker.Pick(postRoll, pick).RuntimeMs;
        return length;
    }

    private IReadOnlyList<EngineProgram> Padding(GroupContext context, Writer writer, DateTimeOffset to)
    {
        var tail = ActiveRule.Of(context.Fillers[FillerRole.Tail]);
        if (tail is not null)
        {
            while (writer.Time < to)
            {
                var fitted = false;
                for (var attempt = 0; attempt <= tail.Rule.ClipCount && !fitted; attempt++)
                {
                    var clip = writer.Pick(tail);
                    if (clip.RuntimeMs <= EngineTime.LengthMs(writer.Time, to))
                    {
                        writer.Clip(clip, ProgramRole.Tail, clip.RuntimeMs);
                        fitted = true;
                    }
                }
                if (!fitted)
                    break;
            }
        }

        var fallback = ActiveRule.Of(context.Fillers[FillerRole.Fallback]);
        if (fallback is not null)
        {
            // One clip per group, looped: the pick number is fixed so a resumed loop plays the same clip.
            var clip = new ClipPicker(context.Channel.Seed, context.GroupId).Pick(fallback, 0);
            while (writer.Time < to)
                writer.Clip(clip, ProgramRole.Fallback, Math.Min(clip.RuntimeMs, EngineTime.LengthMs(writer.Time, to)));
        }

        while (writer.Time < to)
        {
            var end = calendar.NextGridPoint(context.Channel.Zone, context.Channel.RoundStartMinutes, writer.Time);
            writer.ItemLess(end < to ? end : to);
        }
        return writer.Programs;
    }

    private static bool IdentPlays(GroupContext context, ActiveRule ident, SourceItem content) =>
        (context.AtBlockStart || (context.AtRoundStart && context.Channel.RoundStartMinutes is not null))
        && FillerRules.Holds(ident.Rule.Condition, context.PreviousContent, content);

    private static void PreRoll(GroupContext context, Writer writer, ActiveRule? preRoll, SourceItem content)
    {
        if (preRoll is not null && FillerRules.Holds(preRoll.Rule.Condition, context.PreviousContent, content))
            writer.Clips(preRoll, preRoll.Rule.ClipCount);
    }

    private static void ContinueAfterSegment(
        Writer writer, SourceItem content, long outMs, IReadOnlyList<long> breaks, ActiveRule? midRoll, int doneInBreak)
    {
        if (outMs >= content.RuntimeMs)
            return;
        if (midRoll is not null && breaks.Contains(outMs))
            writer.Clips(midRoll, midRoll.Rule.ClipCount - doneInBreak);
        writer.Content(content, outMs, breaks, midRoll);
    }

    private static int Count(IReadOnlyList<EngineProgram> programs, ProgramRole role) => programs.Count(p => p.Role == role);

    private static ProgramRole RoleOf(FillerRole role) => role switch
    {
        FillerRole.PreRoll => ProgramRole.PreRoll,
        FillerRole.MidRoll => ProgramRole.MidRoll,
        FillerRole.PostRoll => ProgramRole.PostRoll,
        FillerRole.Tail => ProgramRole.Tail,
        FillerRole.Fallback => ProgramRole.Fallback,
        _ => ProgramRole.Ident,
    };

    /// <summary>Appends programs of one group from <see cref="Time"/> on; pick numbers per role start after the kept ones.</summary>
    private sealed class Writer
    {
        private readonly GroupContext _context;
        private readonly ClipPicker _picker;
        private readonly Dictionary<ProgramRole, int> _picks;

        public Writer(GroupContext context, DateTimeOffset start, bool ignoreKept = false)
        {
            _context = context;
            _picker = new ClipPicker(context.Channel.Seed, context.GroupId);
            _picks = ignoreKept
                ? []
                : context.KeptPrograms.GroupBy(p => p.Role).ToDictionary(g => g.Key, g => g.Count());
            Time = start;
        }

        public List<EngineProgram> Programs { get; } = [];

        public DateTimeOffset Time { get; private set; }

        public SourceItem Pick(ActiveRule rule)
        {
            var role = RoleOf(rule.Rule.Role);
            var pick = _picks.GetValueOrDefault(role);
            _picks[role] = pick + 1;
            return _picker.Pick(rule, pick);
        }

        public void Clips(ActiveRule? rule, int count)
        {
            if (rule is null)
                return;
            for (var i = 0; i < count; i++)
            {
                var clip = Pick(rule);
                Clip(clip, RoleOf(rule.Rule.Role), clip.RuntimeMs);
            }
        }

        public void Clip(SourceItem clip, ProgramRole role, long lengthMs) =>
            Add(lengthMs, clip.ItemId, clip.VersionId, 0, lengthMs, role, clip.Title);

        /// <summary>Content from <paramref name="fromMs"/> to the end, split at the breaks after it, each break with its clips.</summary>
        public void Content(SourceItem content, long fromMs, IReadOnlyList<long> breaks, ActiveRule? midRoll)
        {
            var title = FillerRules.DefaultTitle(content);
            var position = fromMs;
            foreach (var at in breaks.Where(b => b > fromMs && b < content.RuntimeMs))
            {
                Add(at - position, content.ItemId, content.VersionId, position, at, ProgramRole.Content, title);
                Clips(midRoll, midRoll?.Rule.ClipCount ?? 0);
                position = at;
            }
            Add(content.RuntimeMs - position, content.ItemId, content.VersionId, position, content.RuntimeMs, ProgramRole.Content, title);
        }

        public void ItemLess(DateTimeOffset end) =>
            Add(EngineTime.LengthMs(Time, end), null, null, 0, 0, ProgramRole.Fallback, string.Empty);

        private void Add(long lengthMs, Guid? itemId, Guid? versionId, long inMs, long outMs, ProgramRole role, string title)
        {
            var end = Time.AddTicks(lengthMs * TimeSpan.TicksPerMillisecond);
            Programs.Add(new EngineProgram(Time, end, itemId, versionId, inMs, outMs, role, null, _context.GroupId, title));
            Time = end;
        }
    }
}
