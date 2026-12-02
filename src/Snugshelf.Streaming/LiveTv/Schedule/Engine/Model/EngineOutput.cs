using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// A materialized program as the engine writes it. <see cref="InMs"/> and <see cref="OutMs"/> are on the version axis;
/// item-less programs have <see cref="ItemId"/> null and an empty <see cref="Title"/>.
/// </summary>
public sealed record EngineProgram(
    DateTimeOffset StartsAt,
    DateTimeOffset EndsAt,
    Guid? ItemId,
    Guid? VersionId,
    long InMs,
    long OutMs,
    ProgramRole Role,
    Guid? EntryId,
    long GroupId,
    string Title);

/// <summary>Result of a run; <see cref="Counters"/> uses the names of <see cref="EngineCounters"/>.</summary>
public sealed record EngineOutput(
    IReadOnlyList<EngineProgram> Programs,
    IReadOnlyDictionary<Guid, EntryPosition> Positions,
    IReadOnlyDictionary<string, long> Counters);

public static class EngineCounters
{
    public const string Skipped = "livetv.skipped";

    public const string Capped = "livetv.capped";
}
