using Snugshelf.Core.Entities;

namespace Snugshelf.Streaming.LiveTv.Schedule.Engine;

/// <summary>
/// Local times of a channel as UTC instants (LIVE_TV "Time zone and daylight-saving rules"). A local time in a gap starts
/// at the first valid instant after the gap; an ambiguous one uses its first occurrence, so a block or fixed start never
/// starts twice in a repeated hour. Round starts are every instant whose local minute is a multiple, both passes of a
/// repeated hour included. Pure and stateless; every result is UTC in whole milliseconds.
/// </summary>
public sealed class ScheduleCalendar
{
    /// <summary>Weekly blocks: the occurrence containing an instant started at most this many days before it.</summary>
    private const int LookAroundDays = 8;

    private const int GridMinutes = 30;

    /// <summary>
    /// Every occurrence overlapping <c>[from, to)</c>, the one running at <paramref name="from"/> included, in start order.
    /// An occurrence ends at the next occurrence start of any block. If two resolve to the same instant (a gap moved
    /// one onto another's start) the later local start wins and the other is skipped that day.
    /// </summary>
    public IReadOnlyList<BlockOccurrence> Occurrences(TimeZoneInfo zone, IReadOnlyList<EngineBlock> blocks, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(blocks);
        if (to <= from || blocks.Count == 0)
            return [];
        var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime).AddDays(-LookAroundDays);
        var lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to, zone).DateTime).AddDays(LookAroundDays);
        var starts = new List<(DateTimeOffset Start, DateTime Local, EngineBlock Block)>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var day = DayFlag(date.DayOfWeek);
            foreach (var block in blocks)
            {
                if ((block.Days & day) == 0)
                    continue;
                var local = date.ToDateTime(block.StartLocal);
                starts.Add((Resolve(zone, local), local, block));
            }
        }
        var ordered = starts
            .GroupBy(s => s.Start)
            .Select(g => g.OrderByDescending(s => s.Local).ThenBy(s => s.Block.Index).First())
            .OrderBy(s => s.Start)
            .ToList();
        var result = new List<BlockOccurrence>();
        for (var i = 0; i + 1 < ordered.Count; i++)
        {
            var occurrence = new BlockOccurrence(ordered[i].Block, ordered[i].Start, ordered[i + 1].Start);
            if (occurrence.End > from && occurrence.Start < to)
                result.Add(occurrence);
        }
        return result;
    }

    /// <summary>
    /// Every start of <paramref name="fixedLocal"/> inside the occurrence (<c>[Start, End)</c>), one per local date, in
    /// order. An occurrence longer than a day has one per day; a time past midnight lies on the next date.
    /// </summary>
    public IReadOnlyList<DateTimeOffset> FixedStarts(TimeZoneInfo zone, BlockOccurrence occurrence, TimeOnly fixedLocal)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentNullException.ThrowIfNull(occurrence);
        var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(occurrence.Start, zone).DateTime).AddDays(-1);
        var lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(occurrence.End, zone).DateTime).AddDays(1);
        var result = new List<DateTimeOffset>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var start = Resolve(zone, date.ToDateTime(fixedLocal));
            if (start >= occurrence.Start && start < occurrence.End)
                result.Add(start);
        }
        return result;
    }

    /// <summary>The first start of <paramref name="fixedLocal"/> in the occurrence at or after <paramref name="from"/>; null when none is left.</summary>
    public DateTimeOffset? NextFixedStart(TimeZoneInfo zone, BlockOccurrence occurrence, TimeOnly fixedLocal, DateTimeOffset from)
    {
        foreach (var start in FixedStarts(zone, occurrence, fixedLocal))
        {
            if (start >= from)
                return start;
        }
        return null;
    }

    /// <summary>The first round start at or after <paramref name="from"/>: local minute a multiple of <paramref name="minutes"/>, seconds zero.</summary>
    public DateTimeOffset NextRoundStart(TimeZoneInfo zone, int minutes, DateTimeOffset from)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, 60);
        var t = CeilingToMinute(from);
        // Bounded: jumps are exact while the offset stays; only across a transition does it walk minute by minute.
        for (var guard = 0; guard < 4 * 24 * 60; guard++)
        {
            var local = TimeZoneInfo.ConvertTime(t, zone);
            var remainder = (local.Hour * 60 + local.Minute) % minutes;
            if (remainder == 0 && local.Second == 0)
                return t;
            var next = t.AddMinutes(minutes - remainder);
            t = zone.GetUtcOffset(next) == local.Offset ? next : t.AddMinutes(1);
        }
        throw new InvalidOperationException($"No round start of {minutes} minutes found in zone '{zone.Id}' after {from:O}.");
    }

    /// <summary>Every round start in <c>[from, to)</c>.</summary>
    public IReadOnlyList<DateTimeOffset> RoundStarts(TimeZoneInfo zone, int minutes, DateTimeOffset from, DateTimeOffset to)
    {
        var result = new List<DateTimeOffset>();
        for (var t = NextRoundStart(zone, minutes, from); t < to; t = NextRoundStart(zone, minutes, t.AddMinutes(1)))
            result.Add(t);
        return result;
    }

    /// <summary>
    /// Where an item-less fallback program starting at <paramref name="from"/> ends: the next round start strictly after
    /// it, or without round starts the next local :00 or :30, so none is longer than 30 minutes.
    /// </summary>
    public DateTimeOffset NextGridPoint(TimeZoneInfo zone, int? roundStartMinutes, DateTimeOffset from) =>
        NextRoundStart(zone, roundStartMinutes ?? GridMinutes, from.AddTicks(1));

    /// <summary>
    /// The instant of a local wall-clock time: in a gap the first valid instant after it, when ambiguous the first
    /// occurrence. Whole milliseconds.
    /// </summary>
    public static DateTimeOffset Resolve(TimeZoneInfo zone, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(zone);
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(local))
        {
            var offsets = zone.GetAmbiguousTimeOffsets(local);
            return EngineTime.Floor(new DateTimeOffset(local - offsets.Max(), TimeSpan.Zero));
        }
        if (!zone.IsInvalidTime(local))
            return EngineTime.Floor(new DateTimeOffset(local - zone.GetUtcOffset(local), TimeSpan.Zero));
        var before = zone.GetUtcOffset(local.AddDays(-1));
        var after = zone.GetUtcOffset(local.AddDays(1));
        var low = new DateTimeOffset(local - (before > after ? before : after), TimeSpan.Zero);
        var high = new DateTimeOffset(local - (before > after ? after : before), TimeSpan.Zero);
        // Smallest whole-ms instant whose local clock is at or past the requested time: the end of the gap.
        var lowMs = low.UtcTicks / TimeSpan.TicksPerMillisecond;
        var highMs = high.UtcTicks / TimeSpan.TicksPerMillisecond;
        while (lowMs < highMs)
        {
            var mid = lowMs + ((highMs - lowMs) / 2);
            var clock = TimeZoneInfo.ConvertTime(new DateTimeOffset(mid * TimeSpan.TicksPerMillisecond, TimeSpan.Zero), zone).DateTime;
            if (clock >= local)
                highMs = mid;
            else
                lowMs = mid + 1;
        }
        return new DateTimeOffset(lowMs * TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    public static WeekDays DayFlag(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => WeekDays.Monday,
        DayOfWeek.Tuesday => WeekDays.Tuesday,
        DayOfWeek.Wednesday => WeekDays.Wednesday,
        DayOfWeek.Thursday => WeekDays.Thursday,
        DayOfWeek.Friday => WeekDays.Friday,
        DayOfWeek.Saturday => WeekDays.Saturday,
        _ => WeekDays.Sunday,
    };

    private static DateTimeOffset CeilingToMinute(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        var remainder = ticks % TimeSpan.TicksPerMinute;
        return new DateTimeOffset(remainder == 0 ? ticks : ticks - remainder + TimeSpan.TicksPerMinute, TimeSpan.Zero);
    }
}
