using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

internal sealed partial class EngineRun
{
    /// <summary>
    /// Restores the walk from <see cref="EngineInput.Resume"/>: the last kept group is reopened (its layout, post-roll and
    /// padding continue through the planner's suffix rule) and the pass of its entry is replayed from the kept groups of
    /// its occurrence. Without kept programs, or after a hole (server down), the walk starts fresh at <c>Resume.Start</c>.
    /// </summary>
    private void Start()
    {
        var resume = _input.Resume;
        var kept = resume.KeptGroupPrograms;
        _nextGroupId = Math.Max(resume.NextGroupId, kept.Count == 0 ? 0 : kept.Max(p => p.GroupId) + 1);
        _lastContent = resume.LastContent;
        if (kept.Count == 0 || kept[^1].EndsAt < resume.Start)
        {
            _cursor = EngineTime.Floor(resume.Start);
            _open = null;
            _walk = Walk.Enter(_timeline.At(_cursor), _cursor);
            return;
        }
        _cursor = kept[^1].EndsAt;
        var groupStart = kept[0].StartsAt;
        var occurrence = _timeline.At(groupStart);
        var entryId = kept.Select(p => p.EntryId).FirstOrDefault(id => id is not null);
        var lastContent = kept.LastOrDefault(p => p.Role == ProgramRole.Content);
        if (entryId is null && lastContent is null)
        {
            var padding = PaddingGroup(kept[0].GroupId, occurrence, groupStart);
            padding.Programs.AddRange(kept);
            _open = padding;
            _walk = Walk.Enter(occurrence, groupStart);
            return;
        }
        ResumeContentGroup(kept, occurrence, entryId, lastContent);
    }

    private void ResumeContentGroup(IReadOnlyList<EngineProgram> kept, BlockOccurrence occurrence, Guid? entryId, EngineProgram? lastContent)
    {
        var groupId = kept[0].GroupId;
        var groupStart = kept[0].StartsAt;
        var entry = entryId is { } id ? _entries.GetValueOrDefault(id) : null;
        var inBlock = entry is not null && entry.BlockId == occurrence.Block.Id;
        var history = HistoryGroups(occurrence, groupId);
        SourceItem? content = null;
        ContentUnit? unit = null;
        var part = 0;
        SequencerPick? pick = null;
        var previous = PreviousContent(groupId);

        if (lastContent is null && inBlock)
        {
            // Only ident or pre-roll kept: the content was never materialized, so it is chosen again from the stored position.
            previous = _lastContent;
            var sequencer = _sequencers[entry!.Id];
            if (history.Count > 0 && history[^1].EntryId == entry.Id
                && history[^1].ItemId is { } before && sequencer.UnitOf(before, Position(entry.Id)) is { } running
                && running.Part + 1 < running.Unit.Items.Count)
            {
                (unit, part) = (running.Unit, running.Part + 1);
            }
            else if (sequencer.Next(Position(entry.Id), Recent(entry.Id), groupStart) is { } chosen)
            {
                (unit, part, pick) = (chosen.Unit, 0, chosen);
            }
            content = unit?.Items[part];
        }
        else if (lastContent is { ItemId: { } itemId })
        {
            content = _input.Resume.LastContent is { } last && last.ItemId == itemId ? last : _itemsById.GetValueOrDefault(itemId);
            if (content is not null && inBlock && _sequencers[entry!.Id].UnitOf(itemId, Position(entry.Id)) is { } found)
                (unit, part) = found;
        }

        var context = new GroupContext(Channel, FillerSet.For(_input, entry?.BlockId), groupId, groupStart,
            groupStart == occurrence.Start, _timeline.IsRoundStart(groupStart), previous, []);
        var group = new Group(groupId, occurrence, groupStart, context, isContentGroup: true)
        {
            Entry = inBlock ? entry : null,
            EntryId = entry?.Id,
            Content = content,
            Unit = unit ?? (content is null ? null : new ContentUnit([content])),
            Part = unit is null ? 0 : part,
            Pick = pick,
            Committed = lastContent is not null,
        };
        group.Programs.AddRange(kept);
        _open = group;
        _walk = inBlock && content is not null
            ? Replay(occurrence, entry!, history, new HistoryGroup(groupId, groupStart, entry!.Id, content.ItemId))
            : inBlock
                ? Replay(occurrence, entry!, history, new HistoryGroup(groupId, groupStart, entry!.Id, null))
                : new Walk { Occurrence = occurrence, FixedFrom = occurrence.Start, EntryAt = occurrence.Start, LastGroupStart = groupStart };

        var layoutEnd = kept.Last(p => IsLayoutRole(p.Role)).EndsAt;
        if (content is null)
        {
            // A purged running program or a vanished entry without content: the group ends where it is.
            group.ContentEnd = lastContent?.EndsAt ?? layoutEnd;
            group.PostRoll = PostRollState.Done;
            return;
        }
        var layout = _planner.Layout(context with { KeptPrograms = group.Programs }, content);
        group.WorstPostRollMs = layout.PostRollLengthMs;
        group.PostRoll = kept.Any(p => p.Role is ProgramRole.Tail or ProgramRole.Fallback) ? PostRollState.Done : PostRollState.Pending;
        if (inBlock)
        {
            foreach (var program in layout.Programs)
            {
                if (!Emit(group, program, checkUntil: false))
                    return;
            }
        }
        group.ContentEnd = group.Programs.Last(p => IsLayoutRole(p.Role)).EndsAt;
    }

    /// <summary>
    /// The pass state after <paramref name="last"/>: the run of consecutive groups of its entry in the occurrence, cut
    /// into units (multi-part continuations) and passes (<c>Count</c> units, <c>Duration</c> window, <c>Flood</c> limit).
    /// </summary>
    private Walk Replay(BlockOccurrence occurrence, EngineEntry entry, IReadOnlyList<HistoryGroup> history, HistoryGroup last)
    {
        var entries = EntriesOf(occurrence.Block);
        var sequencer = _sequencers[entry.Id];
        var all = new List<HistoryGroup>(history) { last };
        var first = all.Count - 1;
        while (first > 0 && all[first - 1].EntryId == entry.Id)
            first--;
        var units = new List<List<HistoryGroup>>();
        for (var i = first; i < all.Count; i++)
        {
            if (units.Count > 0 && IsNextPart(sequencer, entry, units[^1][^1].ItemId, all[i].ItemId))
                units[^1].Add(all[i]);
            else
                units.Add([all[i]]);
        }
        DateTimeOffset? passRef = first > 0 ? all[first - 1].Start : null;
        var passStart = units[0][0].Start;
        var limit = LimitOf(occurrence, entries, entry, passStart, passRef);
        var count = 0;
        for (var k = 0; k < units.Count; k++)
        {
            var unitStart = units[k][0].Start;
            if (k > 0 && StartsPass(entry, count, unitStart, limit))
            {
                passRef = units[k - 1][^1].Start;
                passStart = unitStart;
                limit = LimitOf(occurrence, entries, entry, passStart, passRef);
                count = 0;
            }
            count++;
        }
        var pointer = 0;
        while (pointer < entries.Count && entries[pointer].Id != entry.Id)
            pointer++;
        return new Walk
        {
            Occurrence = occurrence,
            FixedFrom = occurrence.Start,
            EntryAt = occurrence.Start,
            Pointer = pointer,
            PassOpen = true,
            UnitsInPass = count,
            Limit = limit,
            LastGroupStart = last.Start,
        };
    }

    private static bool StartsPass(EngineEntry entry, int unitsInPass, DateTimeOffset unitStart, DateTimeOffset? limit) =>
        entry.PlayMode switch
        {
            SchedulePlayMode.One => true,
            SchedulePlayMode.Count => unitsInPass >= Math.Max(1, entry.Count ?? 1),
            _ => limit is { } end && unitStart >= end,
        };

    private DateTimeOffset? LimitOf(BlockOccurrence occurrence, IReadOnlyList<EngineEntry> entries, EngineEntry entry,
        DateTimeOffset passStart, DateTimeOffset? passRef) =>
        entry.PlayMode switch
        {
            SchedulePlayMode.Duration => passStart.AddMilliseconds(DurationMs(entry)),
            SchedulePlayMode.Flood => FloodLimit(occurrence, entries, entry, passRef, occurrence.Start),
            _ => null,
        };

    private bool IsNextPart(EntrySequencer sequencer, EngineEntry entry, Guid? previous, Guid? item) =>
        previous is { } before && item is { } after
        && sequencer.UnitOf(before, Position(entry.Id)) is { } running
        && running.Part + 1 < running.Unit.Items.Count
        && running.Unit.Items[running.Part + 1].ItemId == after;

    /// <summary>Content groups of <see cref="ResumeState.OccurrencePrograms"/> that start inside the occurrence, before the group <paramref name="lastGroupId"/>.</summary>
    private List<HistoryGroup> HistoryGroups(BlockOccurrence occurrence, long lastGroupId) =>
        [.. _input.Resume.OccurrencePrograms
            .Where(p => p.GroupId != lastGroupId)
            .GroupBy(p => p.GroupId)
            .Select(g => new
            {
                Start = g.Min(p => p.StartsAt),
                EntryId = g.Select(p => p.EntryId).FirstOrDefault(id => id is not null),
                Content = g.Where(p => p.Role == ProgramRole.Content).OrderBy(p => p.StartsAt).FirstOrDefault(),
                GroupId = g.Key,
            })
            .Where(g => (g.EntryId is not null || g.Content is not null) && g.Start >= occurrence.Start && g.Start < occurrence.End)
            .OrderBy(g => g.Start)
            .Select(g => new HistoryGroup(g.GroupId, g.Start, g.EntryId, g.Content?.ItemId))];

    /// <summary>The item of the last content program before the group <paramref name="groupId"/>, when it is still in a source.</summary>
    private SourceItem? PreviousContent(long groupId) =>
        _input.Resume.OccurrencePrograms
            .Where(p => p.GroupId != groupId && p.Role == ProgramRole.Content && p.StartsAt < _input.Resume.KeptGroupPrograms[0].StartsAt)
            .OrderBy(p => p.StartsAt)
            .LastOrDefault() is { ItemId: { } itemId }
            ? _itemsById.GetValueOrDefault(itemId)
            : null;

    private static bool IsLayoutRole(ProgramRole role) =>
        role is ProgramRole.Ident or ProgramRole.PreRoll or ProgramRole.Content or ProgramRole.MidRoll;

    private sealed record HistoryGroup(long GroupId, DateTimeOffset Start, Guid? EntryId, Guid? ItemId);
}
