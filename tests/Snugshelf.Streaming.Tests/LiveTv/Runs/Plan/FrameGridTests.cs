using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.Streaming.Tests.LiveTv.Runs.Plan;

/// <summary>Output frame grid (plan D-12): frame index = round((t - epoch) x fps), half up.</summary>
public sealed class FrameGridTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At(double seconds) => Epoch + TimeSpan.FromSeconds(seconds);

    [Theory]
    [InlineData(25, 0, 0)]
    [InlineData(25, 20.013, 500)]
    [InlineData(25, 50.030, 1251)]
    [InlineData(25, 4.5, 113)]
    [InlineData(25, 4.519, 113)]
    [InlineData(25, -0.02, 0)]
    [InlineData(25, -0.021, -1)]
    [InlineData(30, 20.013, 600)]
    [InlineData(30, 50.030, 1501)]
    [InlineData(30, 4.5, 135)]
    public void Frame_of_a_channel_time(int fps, double seconds, long frame)
    {
        Assert.Equal(frame, new FrameGrid(Epoch, fps).FrameOf(At(seconds)));
    }

    [Theory]
    [InlineData(25, 500, 751, "20", "30.04")]
    [InlineData(30, 600, 901, "20", "30.033333")]
    public void Programs_of_20_013_s_then_30_017_s_meet_on_one_frame(int fps, long firstFrames, long secondFrames, string first, string second)
    {
        var grid = new FrameGrid(Epoch, fps);
        var boundary = At(20.013);
        var firstEnd = grid.FrameOf(boundary);
        var secondStart = grid.FrameOf(boundary);

        Assert.Equal(firstEnd, secondStart);
        Assert.Equal(firstFrames, firstEnd - grid.FrameOf(Epoch));
        Assert.Equal(secondFrames, grid.FrameOf(At(50.030)) - secondStart);
        Assert.Equal(first, grid.SecondsOf(firstFrames).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(second, grid.SecondsOf(secondFrames).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Frames_400_days_after_the_epoch_stay_exact()
    {
        var grid = new FrameGrid(Epoch, 30);

        Assert.Equal(400L * 86_400 * 30, grid.FrameOf(Epoch.AddDays(400)));
        Assert.Equal(400m * 86_400, grid.SecondsOf(400L * 86_400 * 30));
    }
}
