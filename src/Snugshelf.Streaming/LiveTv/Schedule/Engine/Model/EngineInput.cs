using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// The engine model (plan <c>m6-schedule</c> T1, binding for the sequencer, the filler planner and the builder): immutable,
/// no EF types, instants UTC in whole milliseconds (<see cref="EngineTime"/>), lengths as <c>long</c> milliseconds.
/// </summary>
public sealed record EngineChannel(long Seed, TimeZoneInfo Zone, int? RoundStartMinutes, DateTimeOffset Epoch);

public sealed record EngineBlock(Guid Id, int Index, WeekDays Days, TimeOnly StartLocal);

public sealed record EngineEntry(
    Guid Id,
    Guid BlockId,
    int Index,
    ScheduleSourceKind SourceKind,
    ScheduleOrder Order,
    SchedulePlayMode PlayMode,
    int? Count,
    int? DurationMinutes,
    TimeOnly? FixedStartLocal,
    int? MinRepeatDistance,
    string? CustomTitle,
    bool KeepMultiPartTogether);

/// <summary>
/// An eligible item of a source (or a clip of a filler rule) with the version it plays. <see cref="ChapterStartsMs"/>
/// are chapter starts on the version axis (<c>VersionChapters</c>). <see cref="Role"/> is the role of the item's kind (D165),
/// null for a kind no library type registers.
/// </summary>
public sealed record SourceItem(
    Guid ItemId,
    Guid VersionId,
    ItemKind Kind,
    ItemKindRole? Role,
    Guid? ShowId,
    int? Season,
    int? Episode,
    string Title,
    string? ShowTitle,
    long RuntimeMs,
    DateTimeOffset CreatedAt,
    IReadOnlyList<long> ChapterStartsMs);

/// <summary>A filler preset as the engine sees it, with the clips it may pick in preset order.</summary>
public sealed record FillerRule(
    FillerRole Role,
    Guid PresetId,
    FillerCondition Condition,
    MidRollMode? MidRollMode,
    int? IntervalMinutes,
    int MinSpacingMinutes,
    int ClipCount,
    FillerOrder Order,
    IReadOnlyList<SourceItem> Clips);

public sealed record EntryPosition(int Round, int Index, long RoundSeed, DateTimeOffset RoundStartedAt);

/// <summary>
/// Where a run continues. <see cref="KeptGroupPrograms"/> are the kept programs of the last group,
/// <see cref="OccurrencePrograms"/> the kept programs of every role of the current occurrence as whole groups (exact
/// rule in the remarks of <see cref="ScheduleEngine"/>),
/// <see cref="RecentContentPerEntry"/> the content item ids of the newest groups per random entry (oldest first), and
/// <see cref="LastContent"/> the item of the last kept content program loaded by id regardless of eligibility (null when
/// its <c>ItemId</c> is null; conditions after a resume compare against it, null = the condition holds).
/// </summary>
public sealed record ResumeState(
    DateTimeOffset Start,
    long NextGroupId,
    IReadOnlyList<EngineProgram> KeptGroupPrograms,
    IReadOnlyList<EngineProgram> OccurrencePrograms,
    IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> RecentContentPerEntry,
    SourceItem? LastContent);

/// <summary>
/// One engine run. <see cref="Sources"/> and <see cref="Positions"/> are keyed by <see cref="EngineEntry.Id"/>,
/// <see cref="BlockFillers"/> by <see cref="EngineBlock.Id"/>. <see cref="MaxPrograms"/> is 20,000 in production.
/// </summary>
public sealed record EngineInput(
    EngineChannel Channel,
    IReadOnlyList<EngineBlock> Blocks,
    IReadOnlyList<EngineEntry> Entries,
    IReadOnlyDictionary<Guid, IReadOnlyList<SourceItem>> Sources,
    IReadOnlyDictionary<Guid, EntryPosition> Positions,
    IReadOnlyList<FillerRule> ChannelFillers,
    IReadOnlyDictionary<Guid, IReadOnlyList<FillerRule>> BlockFillers,
    ResumeState Resume,
    DateTimeOffset Until,
    int MaxPrograms)
{
    public const int ProductionMaxPrograms = 20_000;
}
