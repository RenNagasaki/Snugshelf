namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The Data API quota gate (D164 (3)): after a <c>quotaExceeded</c> no Data API request goes out until the next midnight
/// Pacific time, when Google resets the daily quota. Feeds are not affected.
/// </summary>
internal sealed class YouTubeQuota(TimeProvider time)
{
    private static readonly TimeZoneInfo Pacific = FindPacific();

    private long _closedUntilTicks;

    public bool IsExceeded => time.GetUtcNow().UtcTicks < Interlocked.Read(ref _closedUntilTicks);

    public DateTimeOffset? ClosedUntil => IsExceeded ? new DateTimeOffset(Interlocked.Read(ref _closedUntilTicks), TimeSpan.Zero) : null;

    public void Close() => Interlocked.Exchange(ref _closedUntilTicks, NextReset(time.GetUtcNow()).UtcTicks);

    /// <summary>The next midnight in <c>America/Los_Angeles</c> after <paramref name="now"/>.</summary>
    public static DateTimeOffset NextReset(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Pacific);
        var midnight = local.Date.AddDays(1);
        return new DateTimeOffset(midnight, Pacific.GetUtcOffset(midnight)).ToUniversalTime();
    }

    private static TimeZoneInfo FindPacific()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone("Pacific", TimeSpan.FromHours(-8), "Pacific", "Pacific");
        }
    }
}
