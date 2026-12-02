namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// Whole milliseconds in UTC: exact on both providers (Postgres stores microseconds, SQLite ticks), so a resumed run
/// reads back exactly what the previous one wrote.
/// </summary>
public static class EngineTime
{
    public static DateTimeOffset Floor(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - (ticks % TimeSpan.TicksPerMillisecond), TimeSpan.Zero);
    }

    public static DateTimeOffset Ceiling(DateTimeOffset value)
    {
        var floor = Floor(value);
        return floor.UtcTicks == value.UtcTicks ? floor : floor.AddMilliseconds(1);
    }

    public static long LengthMs(DateTimeOffset from, DateTimeOffset to) => (to.UtcTicks - from.UtcTicks) / TimeSpan.TicksPerMillisecond;
}

/// <summary>A block occurrence: from its start to the next block occurrence start of the channel.</summary>
public sealed record BlockOccurrence(EngineBlock Block, DateTimeOffset Start, DateTimeOffset End);
