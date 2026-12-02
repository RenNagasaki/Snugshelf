using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>The filler rule per role of one block: a block rule overrides the channel-wide rule of the same role.</summary>
public sealed class FillerSet
{
    private readonly Dictionary<FillerRole, FillerRule> _rules = [];

    public FillerSet(IReadOnlyList<FillerRule> channelWide, IReadOnlyList<FillerRule>? block = null)
    {
        ArgumentNullException.ThrowIfNull(channelWide);
        foreach (var rule in channelWide)
            _rules[rule.Role] = rule;
        foreach (var rule in block ?? [])
            _rules[rule.Role] = rule;
    }

    public static FillerSet Empty { get; } = new([]);

    /// <summary>The block's rules over the channel-wide ones; an unknown block id uses the channel-wide rules only.</summary>
    public static FillerSet For(EngineInput input, Guid? blockId)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new FillerSet(input.ChannelFillers,
            blockId is { } id && input.BlockFillers.TryGetValue(id, out var block) ? block : null);
    }

    public FillerRule? this[FillerRole role] => _rules.GetValueOrDefault(role);
}

/// <summary>
/// What the filler planner needs about one group. For a continued group <see cref="Start"/>, <see cref="AtBlockStart"/>
/// and <see cref="AtRoundStart"/> describe the group's original first program (<c>KeptPrograms[0]</c>), never the resume
/// instant. <see cref="KeptPrograms"/> are the group's programs already materialized; pick numbers continue from them.
/// </summary>
public sealed record GroupContext(
    EngineChannel Channel,
    FillerSet Fillers,
    long GroupId,
    DateTimeOffset Start,
    bool AtBlockStart,
    bool AtRoundStart,
    SourceItem? PreviousContent,
    IReadOnlyList<EngineProgram> KeptPrograms);

/// <summary>
/// Ident, pre-roll, content segments and mid-rolls of a group. <see cref="LengthMs"/> and <see cref="PostRollLengthMs"/>
/// describe the whole group (for the fit rule), even when <see cref="Programs"/> holds only the suffix after the kept
/// programs; <see cref="PostRollLengthMs"/> is the post-roll length if its condition held (0 without a rule).
/// </summary>
public sealed record GroupLayout(IReadOnlyList<EngineProgram> Programs, long LengthMs, long PostRollLengthMs);

/// <summary>
/// Fillers of a group (plan <c>m6-schedule</c> T3, consumed by the sequencer). <see cref="Layout"/> and
/// <see cref="PostRoll"/> are suffix functions: they compute the one-shot layout from the group's original start and return
/// only the programs after the last program in <see cref="GroupContext.KeptPrograms"/>, shifted to start where that one
/// ends. A kept post-roll program means its condition held, so <see cref="PostRoll"/> returns the rest without checking
/// it again; a kept content segment continues from its out-point.
/// </summary>
public interface IFillerPlanner
{
    GroupLayout Layout(GroupContext context, SourceItem content);

    /// <summary>The post-roll starting at <paramref name="start"/>, its condition checked against <paramref name="nextContent"/>.</summary>
    IReadOnlyList<EngineProgram> PostRoll(GroupContext context, SourceItem content, SourceItem? nextContent, DateTimeOffset start);

    /// <summary>
    /// Fills <paramref name="from"/> to <paramref name="to"/> exactly: <c>Tail</c> clips, then a looped <c>Fallback</c>
    /// clip, then item-less fallback programs on the grid (<see cref="ScheduleCalendar.NextGridPoint"/>) with an empty title.
    /// </summary>
    IReadOnlyList<EngineProgram> Pad(GroupContext context, DateTimeOffset from, DateTimeOffset to);
}
