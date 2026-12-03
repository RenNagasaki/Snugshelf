namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The playlist window of a run on the schedule clock (plan D-2): <see cref="Segments"/> = the ready cells up to
/// min(newest ready cell, cell of now + AheadSeconds), at most WindowSegments with consecutive numbers, never a negative
/// cell; <see cref="Delete"/> = the ready cells older than the window start minus KeepSegments.
/// </summary>
public sealed record LiveWindow(int SegmentSeconds, IReadOnlyList<LiveCell> Segments, IReadOnlyList<long> Delete)
{
    public long? FirstSequence => Segments.Count > 0 ? Segments[0].Sequence : null;

    public static LiveWindow Of(SegmentGrid grid, IReadOnlyList<LiveCell> readyCells, DateTimeOffset now, int aheadSeconds, int windowSegments,
        int keepSegments)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(readyCells);
        ArgumentOutOfRangeException.ThrowIfLessThan(windowSegments, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(keepSegments);
        var limit = grid.CellOf(now.AddSeconds(aheadSeconds));
        var eligible = readyCells.Where(c => c.Sequence >= 0 && c.Sequence <= limit).OrderBy(c => c.Sequence).ToList();
        if (eligible.Count == 0)
            return new LiveWindow(grid.SegmentSeconds, [], []);
        var first = eligible.Count - 1;
        while (first > 0 && eligible.Count - first < windowSegments && eligible[first - 1].Sequence == eligible[first].Sequence - 1)
            first--;
        var start = eligible[first].Sequence;
        var delete = readyCells.Where(c => c.Sequence < start - keepSegments).Select(c => c.Sequence).Order().ToList();
        return new LiveWindow(grid.SegmentSeconds, eligible[first..], delete);
    }
}
