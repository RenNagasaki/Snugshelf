namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The output frame grid of a run (plan D-12): a channel time maps to frame round((t - epoch) x fps), half up. Program
/// starts and ends go through it, so consecutive programs meet on one frame and never overlap or leave a gap.
/// </summary>
public sealed class FrameGrid
{
    public FrameGrid(DateTimeOffset epoch, int fps)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fps, 1);
        Epoch = epoch;
        Fps = fps;
    }

    public DateTimeOffset Epoch { get; }

    public int Fps { get; }

    public long FrameOf(DateTimeOffset time) =>
        GridMath.FloorDiv(((time - Epoch).Ticks * Fps * 2) + TimeSpan.TicksPerSecond, 2 * TimeSpan.TicksPerSecond);

    /// <summary>Seconds of <paramref name="frames"/> frames, exact.</summary>
    public decimal SecondsOf(long frames) => (decimal)frames / Fps;
}
