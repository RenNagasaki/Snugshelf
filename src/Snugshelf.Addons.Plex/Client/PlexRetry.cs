namespace Snugshelf.Addons.Plex;

/// <summary>
/// The waits on 429 (plex.tv may lock out for long periods, IMPORT "Unofficial Plex endpoints"): <see cref="Attempts"/> tries in
/// all, between them the setting <c>retry-delay</c>, doubled per try, or a shorter <c>Retry-After</c>.
/// </summary>
internal static class PlexRetry
{
    public const int Attempts = 3;

    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    public static TimeSpan Wait(TimeSpan delay, int attempt, TimeSpan? retryAfter)
    {
        var backoff = delay * Math.Pow(2, attempt - 1);
        var wait = retryAfter is { } after && after > TimeSpan.Zero && after < backoff ? after : backoff;
        return wait > MaxWait ? MaxWait : wait;
    }
}
