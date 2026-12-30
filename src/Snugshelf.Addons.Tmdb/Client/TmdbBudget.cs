using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Providers;

namespace Snugshelf.Addons.Tmdb;

/// <summary>What the host is waiting for; it decides how long a call may take (<see cref="TmdbBudget.LimitOf"/>).</summary>
internal enum TmdbCallKind
{
    /// <summary>Match, data or season of a refresh (host limit 30 s).</summary>
    Refresh,

    /// <summary>A call a user waits for: search, title, details, person, similar titles, image (host limit 5 s).</summary>
    Request,

    /// <summary>A catalogue list page (host limit 15 s).</summary>
    List,

    /// <summary>The aired episodes of a series (host limit 10 s).</summary>
    AiredEpisodes,
}

/// <summary>
/// Ends a provider call shortly before the host's limit with <see cref="ProviderUnavailableException"/>, so a slow service is an
/// outage and never <c>addon.handler_failed</c>. A cancelled caller stays a cancellation. Runs on the clock of <see cref="AddonContext"/>.
/// </summary>
internal sealed class TmdbBudget(AddonContext context)
{
    public static TimeSpan LimitOf(TmdbCallKind kind) => kind switch
    {
        TmdbCallKind.Refresh => TimeSpan.FromSeconds(28),
        TmdbCallKind.Request => TimeSpan.FromSeconds(4.5),
        TmdbCallKind.List => TimeSpan.FromSeconds(14),
        TmdbCallKind.AiredEpisodes => TimeSpan.FromSeconds(9),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary><paramref name="call"/> must observe the token it gets; that token ends with the budget or the caller.</summary>
    public async Task<T> RunAsync<T>(TmdbCallKind kind, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var end = new CancellationTokenSource(LimitOf(kind), context.TimeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, end.Token);
        try
        {
            return await call(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new ProviderUnavailableException("The service did not answer in time.");
        }
    }
}
