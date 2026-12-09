namespace Snugshelf.Integrations.Sync;

/// <summary>Timing of the library sync (timer <c>arr-library-sync</c>, D148); tests set the values per <c>services.Configure</c>.</summary>
public sealed class ArrLibrarySyncOptions
{
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Quiet time after a webhook or target trigger: a burst of imports is one run.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>At the latest this long after the first trigger, even when more keep coming.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);
}
