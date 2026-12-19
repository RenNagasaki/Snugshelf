namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The fixed segment grid of a channel run or a shift stream (LIVE_TV "Wave 0e additions", plan D-2): segment <c>n</c>
/// covers <c>[Epoch + n x SegmentSeconds, Epoch + (n + 1) x SegmentSeconds)</c> and its media sequence number is
/// <c>n</c>. A shift stream uses the same grid with <see cref="Epoch"/> = its start.
/// </summary>
public sealed class SegmentGrid
{
    public SegmentGrid(DateTimeOffset epoch, int segmentSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segmentSeconds, 1);
        Epoch = epoch;
        SegmentSeconds = segmentSeconds;
    }

    public DateTimeOffset Epoch { get; }

    public int SegmentSeconds { get; }

    private long SegmentTicks => SegmentSeconds * TimeSpan.TicksPerSecond;

    /// <summary>The cell holding <paramref name="time"/> (floor, also before the epoch; negative cells are never served).</summary>
    public long CellOf(DateTimeOffset time) => GridMath.FloorDiv((time - Epoch).Ticks, SegmentTicks);

    public DateTimeOffset StartOf(long cell) => Epoch + TimeSpan.FromTicks(cell * SegmentTicks);

    /// <summary>
    /// Where a program process forces keyframes: <paramref name="start"/> plus every grid point strictly inside
    /// (<paramref name="start"/>, <paramref name="end"/>); empty for an empty range.
    /// </summary>
    public IReadOnlyList<DateTimeOffset> GridPointsIn(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
            return [];
        var points = new List<DateTimeOffset> { start };
        for (var cell = CellOf(start) + 1; StartOf(cell) < end; cell++)
            points.Add(StartOf(cell));
        return points;
    }

    /// <summary>
    /// Groups fragments into cells by the cell of their start, in start order. A cell holds the fragments of one init
    /// only: when the init changes inside a cell, the fragments before the change are dropped, so the cell starts with
    /// the new program's first fragment and keeps its number.
    /// </summary>
    public IReadOnlyList<LiveCell> Cells(IEnumerable<LiveFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        var cells = new List<LiveCell>();
        foreach (var group in fragments.OrderBy(f => f.Start).GroupBy(f => CellOf(f.Start)))
        {
            var list = group.ToList();
            var first = 0;
            for (var i = 1; i < list.Count; i++)
            {
                if (!string.Equals(list[i].InitHash, list[i - 1].InitHash, StringComparison.Ordinal))
                    first = i;
            }
            cells.Add(new LiveCell(group.Key, list[first..]));
        }
        return cells;
    }
}

/// <summary>One fMP4 fragment FFmpeg wrote: one keyframe interval, <see cref="Duration"/> in seconds.</summary>
public sealed record LiveFragment(string File, DateTimeOffset Start, double Duration, string InitHash);

/// <summary>A segment: the fragments of one grid cell in order, all with the same init.</summary>
public sealed record LiveCell(long Sequence, IReadOnlyList<LiveFragment> Fragments)
{
    /// <summary>Program date-time of the segment: the start of its first fragment.</summary>
    public DateTimeOffset Start => Fragments[0].Start;

    public double Duration => Fragments.Sum(f => f.Duration);

    public string InitHash => Fragments[0].InitHash;
}

internal static class GridMath
{
    public static long FloorDiv(long value, long divisor)
    {
        var quotient = value / divisor;
        return value % divisor != 0 && (value < 0) != (divisor < 0) ? quotient - 1 : quotient;
    }
}
