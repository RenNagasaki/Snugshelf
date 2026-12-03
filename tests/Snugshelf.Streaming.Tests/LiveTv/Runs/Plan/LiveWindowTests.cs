using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>The playlist window on the schedule clock (plan D-2): AheadSeconds 18, WindowSegments 6, KeepSegments 2.</summary>
public sealed class LiveWindowTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SegmentGrid Grid = new(Epoch, 6);

    private static List<LiveCell> Ready(params long[] cells) =>
        [.. cells.Select(n => new LiveCell(n, [new LiveFragment($"f{n}", Grid.StartOf(n), 6, "a")]))];

    private static List<LiveCell> Range(long from, long to) => Ready([.. Enumerable.Range((int)from, (int)(to - from + 1)).Select(n => (long)n)]);

    private static LiveWindow Window(List<LiveCell> ready, double nowSeconds) =>
        LiveWindow.Of(Grid, ready, Epoch + TimeSpan.FromSeconds(nowSeconds), 18, 6, 2);

    [Fact]
    public void Window_ends_at_the_cell_of_now_plus_ahead_when_more_cells_are_ready()
    {
        // now 60 s -> 78 s = cell 13; FFmpeg is already at cell 20.
        var window = Window(Range(0, 20), 60);

        Assert.Equal([8L, 9L, 10L, 11L, 12L, 13L], window.Segments.Select(s => s.Sequence));
        Assert.Equal(8, window.FirstSequence);
        Assert.Equal([0L, 1L, 2L, 3L, 4L, 5L], window.Delete);
        Assert.Equal(6, window.SegmentSeconds);
    }

    [Fact]
    public void Window_end_moves_only_with_the_schedule_clock()
    {
        Assert.Equal(12, Window(Range(0, 20), 59.999).Segments[^1].Sequence);
        Assert.Equal(13, Window(Range(0, 20), 60).Segments[^1].Sequence);
    }

    [Fact]
    public void Window_ends_at_the_newest_ready_cell_when_fewer_are_ready()
    {
        var window = Window(Range(0, 9), 60);

        Assert.Equal([4L, 5L, 6L, 7L, 8L, 9L], window.Segments.Select(s => s.Sequence));
        Assert.Equal([0L, 1L], window.Delete);
    }

    [Fact]
    public void Window_holds_what_is_ready_below_the_limit_and_deletes_nothing_kept()
    {
        var window = Window(Range(3, 5), 60);

        Assert.Equal([3L, 4L, 5L], window.Segments.Select(s => s.Sequence));
        Assert.Empty(window.Delete);
    }

    [Fact]
    public void Window_numbers_are_consecutive_after_a_gap()
    {
        var window = Window(Ready(0, 1, 2, 3, 4, 5, 7, 8, 9, 10), 60);

        Assert.Equal([7L, 8L, 9L, 10L], window.Segments.Select(s => s.Sequence));
        Assert.Equal([0L, 1L, 2L, 3L, 4L], window.Delete);
    }

    [Fact]
    public void Negative_cells_are_never_served()
    {
        var window = Window(Range(-3, 2), 0);

        Assert.Equal([0L, 1L, 2L], window.Segments.Select(s => s.Sequence));
        Assert.Equal([-3L], window.Delete);
    }

    [Fact]
    public void No_ready_cell_below_the_limit_gives_an_empty_window()
    {
        var window = Window(Range(10, 12), 0);

        Assert.Empty(window.Segments);
        Assert.Null(window.FirstSequence);
        Assert.Empty(window.Delete);
    }
}
