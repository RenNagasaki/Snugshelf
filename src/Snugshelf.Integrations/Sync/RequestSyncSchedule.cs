namespace Snugshelf.Integrations.Sync;

/// <summary>Timing of the request sync (D146). No setting in ARCHITECTURE section 9; tests set the values per <c>services.Configure</c>.</summary>
public sealed class RequestSyncOptions
{
    /// <summary>The timer <c>request-sync</c>.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>Quiet time after a webhook trigger: a grab of a season pack is one run.</summary>
    public TimeSpan Debounce { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>At the latest this long after the first trigger, even when more keep coming.</summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromMinutes(1);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The queue snapshot of an instance that stops answering is kept this long.</summary>
    public TimeSpan StaleSnapshot { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>A request complete in *arr but not present locally is checked at most this often.</summary>
    public TimeSpan PresenceCheck { get; set; } = TimeSpan.FromHours(1);

    /// <summary>TMDB refresh of aired episodes for a season without any.</summary>
    public TimeSpan AiredRefresh { get; set; } = TimeSpan.FromDays(1);

    public int QueuePageSize { get; set; } = 100;

    /// <summary>Up to this many entry ids go into the queue filter; above it the whole queue is read.</summary>
    public int QueueFilterLimit { get; set; } = 100;
}

/// <summary>
/// When the next run is due: every <see cref="RequestSyncOptions.Interval"/>, and after a webhook trigger once
/// <see cref="RequestSyncOptions.Debounce"/> passed without another or <see cref="RequestSyncOptions.MaxDelay"/> since the first.
/// The first run is due at once (requests left <c>Approved</c> by a restart). Thread-safe.
/// </summary>
public sealed class RequestSyncSchedule(TimeProvider time, RequestSyncOptions options)
{
    private readonly Lock _gate = new();
    private DateTimeOffset? _lastRun;
    private DateTimeOffset? _firstTrigger;
    private DateTimeOffset? _lastTrigger;

    public void Trigger()
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            _firstTrigger ??= now;
            _lastTrigger = now;
        }
    }

    public bool Triggered
    {
        get
        {
            lock (_gate)
                return _firstTrigger is not null;
        }
    }

    public bool IsDue()
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (_lastRun is not { } last || now - last >= options.Interval)
                return true;
            return _firstTrigger is { } first && _lastTrigger is { } latest
                && (now - latest >= options.Debounce || now - first >= options.MaxDelay);
        }
    }

    /// <summary>A run starts: triggers until now are covered by it.</summary>
    public void Started()
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            _lastRun = now;
            _firstTrigger = null;
            _lastTrigger = null;
        }
    }
}
