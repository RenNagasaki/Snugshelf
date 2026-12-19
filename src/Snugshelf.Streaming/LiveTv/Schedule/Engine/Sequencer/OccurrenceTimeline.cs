using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine.Sequencer;

/// <summary>
/// The block occurrences of a channel as a gapless timeline, fetched lazily from <see cref="ScheduleCalendar"/>. A channel
/// without any block day has one empty occurrence per local day (<see cref="NoBlock"/>), so padding stays bounded.
/// </summary>
internal sealed class OccurrenceTimeline(ScheduleCalendar calendar, EngineChannel channel, IReadOnlyList<EngineBlock> blocks)
{
    public static readonly EngineBlock NoBlock = new(Guid.Empty, -1, WeekDays.None, TimeOnly.MinValue);

    private const int FetchDays = 9;

    private readonly SortedList<DateTimeOffset, BlockOccurrence> _known = [];

    public BlockOccurrence At(DateTimeOffset instant)
    {
        var found = Find(instant);
        if (found is not null)
            return found;
        foreach (var occurrence in calendar.Occurrences(channel.Zone, blocks, instant, instant.AddDays(FetchDays)))
            _known.TryAdd(occurrence.Start, occurrence);
        return Find(instant) ?? Day(instant);
    }

    public BlockOccurrence After(BlockOccurrence occurrence) => At(occurrence.End);

    public bool IsRoundStart(DateTimeOffset instant) =>
        channel.RoundStartMinutes is { } minutes && calendar.NextRoundStart(channel.Zone, minutes, instant) == instant;

    /// <summary>The next round start at or after <paramref name="instant"/>; the instant itself without round starts.</summary>
    public DateTimeOffset Snap(DateTimeOffset instant) =>
        channel.RoundStartMinutes is { } minutes ? calendar.NextRoundStart(channel.Zone, minutes, instant) : instant;

    private BlockOccurrence? Find(DateTimeOffset instant)
    {
        var keys = _known.Keys;
        int low = 0, high = keys.Count - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            if (keys[mid] <= instant)
                low = mid + 1;
            else
                high = mid - 1;
        }
        if (high < 0)
            return null;
        var candidate = _known.Values[high];
        return candidate.End > instant ? candidate : null;
    }

    private BlockOccurrence Day(DateTimeOffset instant)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, channel.Zone).DateTime);
        var start = ScheduleCalendar.Resolve(channel.Zone, date.ToDateTime(TimeOnly.MinValue));
        var end = ScheduleCalendar.Resolve(channel.Zone, date.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var day = new BlockOccurrence(NoBlock, start, end);
        _known.TryAdd(start, day);
        return day;
    }
}
