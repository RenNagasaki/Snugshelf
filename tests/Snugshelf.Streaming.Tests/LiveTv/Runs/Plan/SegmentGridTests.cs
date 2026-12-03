using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>Segment grid of a run (LIVE_TV "Wave 0e additions", plan D-2): cells, grid points and cell assembly.</summary>
public sealed class SegmentGridTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SegmentGrid Grid = new(Epoch, 6);

    private static DateTimeOffset At(double seconds) => Epoch + TimeSpan.FromSeconds(seconds);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5.999, 0)]
    [InlineData(6, 1)]
    [InlineData(6.001, 1)]
    [InlineData(-0.001, -1)]
    [InlineData(-6, -1)]
    [InlineData(-6.001, -2)]
    public void Cell_is_the_floor_of_the_time_since_the_epoch(double seconds, long cell)
    {
        Assert.Equal(cell, Grid.CellOf(At(seconds)));
    }

    [Fact]
    public void Cell_start_is_the_grid_point()
    {
        Assert.Equal(At(6), Grid.StartOf(1));
        Assert.Equal(At(-6), Grid.StartOf(-1));
        Assert.Equal(Epoch, Grid.StartOf(0));
    }

    [Fact]
    public void Epoch_400_days_in_the_past_keeps_the_numbering()
    {
        var grid = new SegmentGrid(new DateTimeOffset(2025, 10, 28, 0, 0, 0, TimeSpan.Zero), 6);
        var now = new DateTimeOffset(2026, 12, 2, 10, 0, 3, TimeSpan.Zero);

        // 400 days + 36003 s = 34,596,003 s; / 6 = 5,766,000.5
        Assert.Equal(5_766_000, grid.CellOf(now));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), grid.StartOf(5_766_000));
    }

    [Fact]
    public void Grid_points_of_a_program_are_its_start_and_every_grid_point_strictly_inside()
    {
        Assert.Equal([At(4.5), At(6), At(12), At(18)], Grid.GridPointsIn(At(4.5), At(22)));
        Assert.Equal([At(6)], Grid.GridPointsIn(At(6), At(12)));
        Assert.Equal([At(7)], Grid.GridPointsIn(At(7), At(10)));
        Assert.Empty(Grid.GridPointsIn(At(10), At(10)));
    }

    [Fact]
    public void A_boundary_inside_a_cell_puts_both_programs_into_that_cell_in_order()
    {
        var cells = Grid.Cells([
            new LiveFragment("b0", At(10.5), 1.5, "a"),
            new LiveFragment("a0", At(0), 6, "a"),
            new LiveFragment("b1", At(12), 6, "a"),
            new LiveFragment("a1", At(6), 4.5, "a"),
        ]);

        Assert.Equal([0L, 1L, 2L], cells.Select(c => c.Sequence));
        Assert.Equal(["a1", "b0"], cells[1].Fragments.Select(f => f.File));
        Assert.Equal(At(6), cells[1].Start);
        Assert.Equal(6, cells[1].Duration, 9);
    }

    [Fact]
    public void A_3_second_program_lies_inside_one_cell_with_its_neighbours()
    {
        var cells = Grid.Cells([
            new LiveFragment("movie", At(6), 1, "a"),
            new LiveFragment("clip", At(7), 3, "a"),
            new LiveFragment("next", At(10), 2, "a"),
        ]);

        var cell = Assert.Single(cells);
        Assert.Equal(1, cell.Sequence);
        Assert.Equal(["movie", "clip", "next"], cell.Fragments.Select(f => f.File));
    }

    [Fact]
    public void An_init_change_inside_a_cell_drops_the_old_programs_fragments_of_that_cell()
    {
        var cells = Grid.Cells([
            new LiveFragment("a0", At(0), 6, "a"),
            new LiveFragment("a1", At(6), 4.5, "a"),
            new LiveFragment("b0", At(10.5), 1.5, "b"),
            new LiveFragment("b1", At(12), 6, "b"),
        ]);

        Assert.Equal(["a0"], cells[0].Fragments.Select(f => f.File));
        Assert.Equal(["b0"], cells[1].Fragments.Select(f => f.File));
        Assert.Equal(1, cells[1].Sequence);
        Assert.Equal(At(10.5), cells[1].Start);
        Assert.Equal(1.5, cells[1].Duration, 9);
        Assert.Equal("b", cells[1].InitHash);
    }
}
