using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>Exact playlist text (plan D-2, 0e CON-2): program date-time = start of the first fragment, EXTINF = summed durations.</summary>
public sealed class LivePlaylistTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SegmentGrid Grid = new(Epoch, 6);

    private const string InitA = "1111111111111111";

    private static DateTimeOffset At(double seconds) => Epoch + TimeSpan.FromSeconds(seconds);

    private static LiveWindow Window(IEnumerable<LiveFragment> fragments, double nowSeconds) =>
        LiveWindow.Of(Grid, Grid.Cells(fragments), At(nowSeconds), 18, 6, 2);

    [Fact]
    public void Window_of_six_segments()
    {
        var fragments = Enumerable.Range(0, 20).Select(n => new LiveFragment($"f{n}", Grid.StartOf(n), 6, InitA));

        var text = LivePlaylist.Render(Window(fragments, 60));

        Assert.Equal("""
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MEDIA-SEQUENCE:8
            #EXT-X-MAP:URI="1111111111111111/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:48.000Z
            #EXTINF:6.000,
            seg/8.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:54.000Z
            #EXTINF:6.000,
            seg/9.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:01:00.000Z
            #EXTINF:6.000,
            seg/10.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:01:06.000Z
            #EXTINF:6.000,
            seg/11.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:01:12.000Z
            #EXTINF:6.000,
            seg/12.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:01:18.000Z
            #EXTINF:6.000,
            seg/13.m4s

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Boundary_inside_a_cell_is_one_segment_at_the_cell_start()
    {
        var text = LivePlaylist.Render(Window([
            new LiveFragment("a0", At(0), 6, InitA),
            new LiveFragment("a1", At(6), 4.48, InitA),
            new LiveFragment("b0", At(10.48), 1.52, InitA),
            new LiveFragment("b1", At(12), 6, InitA),
        ], 0));

        Assert.Equal("""
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-MAP:URI="1111111111111111/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:00.000Z
            #EXTINF:6.000,
            seg/0.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:06.000Z
            #EXTINF:6.000,
            seg/1.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:12.000Z
            #EXTINF:6.000,
            seg/2.m4s

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Init_mismatch_cell_starts_at_the_program_with_a_discontinuity_and_the_new_map()
    {
        var initB = InitHash.Of([2, 3, 4]);
        var initA = InitHash.Of([1, 2, 3]);
        Assert.NotEqual(initA, initB);

        var text = LivePlaylist.Render(Window([
            new LiveFragment("a0", At(0), 6, initA),
            new LiveFragment("a1", At(6), 4.48, initA),
            new LiveFragment("b0", At(10.48), 1.52, initB),
            new LiveFragment("b1", At(12), 6, initB),
        ], 0));

        Assert.Equal($"""
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-MAP:URI="{initA}/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:00.000Z
            #EXTINF:6.000,
            seg/0.m4s
            #EXT-X-DISCONTINUITY
            #EXT-X-MAP:URI="{initB}/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:10.480Z
            #EXTINF:1.520,
            seg/1.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:12.000Z
            #EXTINF:6.000,
            seg/2.m4s

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Discontinuity_only_where_the_init_differs_from_the_previous_segment()
    {
        var text = LivePlaylist.Render(Window([
            new LiveFragment("a0", At(0), 6, "aaaaaaaaaaaaaaaa"),
            new LiveFragment("b0", At(6), 6, "bbbbbbbbbbbbbbbb"),
            new LiveFragment("b1", At(12), 6, "bbbbbbbbbbbbbbbb"),
            new LiveFragment("a1", At(18), 6, "aaaaaaaaaaaaaaaa"),
        ], 0), discontinuitySequence: 3);

        Assert.Equal("""
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-DISCONTINUITY-SEQUENCE:3
            #EXT-X-MAP:URI="aaaaaaaaaaaaaaaa/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:00.000Z
            #EXTINF:6.000,
            seg/0.m4s
            #EXT-X-DISCONTINUITY
            #EXT-X-MAP:URI="bbbbbbbbbbbbbbbb/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:06.000Z
            #EXTINF:6.000,
            seg/1.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:12.000Z
            #EXTINF:6.000,
            seg/2.m4s
            #EXT-X-DISCONTINUITY
            #EXT-X-MAP:URI="aaaaaaaaaaaaaaaa/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-01T00:00:18.000Z
            #EXTINF:6.000,
            seg/3.m4s

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Timeshift_grid_counts_from_its_start_with_channel_time_date_times()
    {
        var at = new DateTimeOffset(2026, 12, 2, 10, 0, 3, 250, TimeSpan.Zero);
        var grid = new SegmentGrid(at, 6);
        var cells = grid.Cells([
            new LiveFragment("s0", at, 6, InitA),
            new LiveFragment("s1", at.AddSeconds(6), 6.04, InitA),
        ]);

        var text = LivePlaylist.Render(LiveWindow.Of(grid, cells, at, 18, 6, 2));

        Assert.Equal("""
            #EXTM3U
            #EXT-X-VERSION:7
            #EXT-X-TARGETDURATION:6
            #EXT-X-MEDIA-SEQUENCE:0
            #EXT-X-MAP:URI="1111111111111111/init.mp4"
            #EXT-X-PROGRAM-DATE-TIME:2026-12-02T10:00:03.250Z
            #EXTINF:6.000,
            seg/0.m4s
            #EXT-X-PROGRAM-DATE-TIME:2026-12-02T10:00:09.250Z
            #EXTINF:6.040,
            seg/1.m4s

            """.ReplaceLineEndings("\n"), text);
    }

    [Fact]
    public void Target_duration_covers_a_longer_segment()
    {
        var cells = Grid.Cells([new LiveFragment("a", Epoch, 6.6, InitA)]);

        var text = LivePlaylist.Render(LiveWindow.Of(Grid, cells, Epoch, 18, 6, 2));

        Assert.Contains("#EXT-X-TARGETDURATION:7\n", text, StringComparison.Ordinal);
    }
}
