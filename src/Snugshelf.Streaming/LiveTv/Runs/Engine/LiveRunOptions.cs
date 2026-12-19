namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// Settings of the live HLS runtime without a setting of their own (plan D-11), registered with <c>TryAdd</c>.
/// <see cref="ReadRate"/> 1 paces FFmpeg at real time after a burst up to now + <c>LiveTv:AheadSeconds</c>; tests set 0 and move
/// the schedule clock instead. The hooks exist for tests only.
/// </summary>
public sealed class LiveRunOptions
{
    public double ReadRate { get; set; } = 1;

    /// <summary>Test hook: rewrites the arguments of the n-th program process of a run (0-based), e.g. to force another init.</summary>
    public Func<int, IReadOnlyList<string>, IReadOnlyList<string>>? ArgumentsHook { get; set; }

    /// <summary>Test hook: runs inside <c>StopShiftAsync</c>, after the timeshift stream stopped and before the mode goes back to live.</summary>
    public Func<Task>? AfterShiftStop { get; set; }
}
