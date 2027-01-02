using System.Runtime.CompilerServices;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>Who waits for a call; it decides how long the addon may take (<see cref="PlexBudget.LimitOf"/>).</summary>
internal enum PlexCallKind
{
    /// <summary>Only a job: a step of the items or states, a watchlist, the playlists (host limit 15 min).</summary>
    Job,

    /// <summary>A step of the accounts, the test, the active sessions (host limit 2 min).</summary>
    Connection,

    /// <summary>A user: PIN, PIN check, identity, servers, profile (host limit 15 s).</summary>
    SignIn,

    /// <summary>An account picture (host limit 10 s), through <see cref="PlexBudget.PictureAsync"/>.</summary>
    Picture,
}

/// <summary>
/// Ends the addon's work shortly before the host's limit, so a slow Plex is an outage
/// (<see cref="ImportFailureReason.Unreachable"/>) and never <c>addon.handler_failed</c>. A cancelled caller stays a
/// cancellation. Runs on the clock of <see cref="AddonContext"/>.
/// </summary>
internal sealed class PlexBudget(AddonContext context)
{
    public static TimeSpan LimitOf(PlexCallKind kind) => kind switch
    {
        PlexCallKind.Job => TimeSpan.FromMinutes(14),
        PlexCallKind.Connection => TimeSpan.FromSeconds(105),
        PlexCallKind.SignIn => TimeSpan.FromSeconds(14),
        PlexCallKind.Picture => TimeSpan.FromSeconds(9),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>One whole member call. <paramref name="call"/> must observe the token it gets.</summary>
    public async Task<T> RunAsync<T>(PlexCallKind kind, Func<CancellationToken, Task<T>> call, CancellationToken caller)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var step = new PlexStep(LimitOf(kind), context.TimeProvider, caller);
        return await step.RunAsync(call).ConfigureAwait(false);
    }

    /// <summary>
    /// A list: the time starts anew with each element asked for and stands still while the host works on one.
    /// <paramref name="open"/> hands <see cref="PlexStep.Token"/> to everything it calls.
    /// </summary>
    public async IAsyncEnumerable<T> EnumerateAsync<T>(PlexCallKind kind, Func<PlexStep, IAsyncEnumerable<T>> open, [EnumeratorCancellation] CancellationToken caller)
    {
        ArgumentNullException.ThrowIfNull(open);
        using var step = new PlexStep(LimitOf(kind), context.TimeProvider, caller);
        await using var list = open(step).GetAsyncEnumerator(step.Token);
        while (await step.MoveNextAsync(list).ConfigureAwait(false))
            yield return list.Current;
    }

    /// <summary>A picture; its end, like any outage, is no picture.</summary>
    public async Task<byte[]?> PictureAsync(Func<CancellationToken, Task<byte[]?>> call, CancellationToken caller)
    {
        try
        {
            return await RunAsync(PlexCallKind.Picture, call, caller).ConfigureAwait(false);
        }
        catch (ImportSourceUnavailableException)
        {
            return null;
        }
    }
}

/// <summary>The running budget of a call or of the current step of a list.</summary>
internal sealed class PlexStep : IDisposable
{
    /// <summary>The longest plex.tv part of a step.</summary>
    public static readonly TimeSpan PlexTvLimit = TimeSpan.FromSeconds(60);

    /// <summary>What a plex.tv part leaves of the step.</summary>
    public static readonly TimeSpan PlexTvReserve = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _limit;
    private readonly TimeProvider _time;
    private readonly CancellationToken _caller;
    private readonly CancellationTokenSource _end;
    private readonly CancellationTokenSource _either;
    private long _started;

    internal PlexStep(TimeSpan limit, TimeProvider time, CancellationToken caller)
    {
        _limit = limit;
        _time = time;
        _caller = caller;
        _started = time.GetTimestamp();
        _end = new CancellationTokenSource(limit, time);
        _either = CancellationTokenSource.CreateLinkedTokenSource(caller, _end.Token);
    }

    /// <summary>Ends with the step or the caller; the same token for every step of a list.</summary>
    public CancellationToken Token => _either.Token;

    /// <summary>
    /// The plex.tv part of a step, with an end of its own: after <see cref="PlexTvLimit"/> or <see cref="PlexTvReserve"/> before
    /// the end of the step, whichever comes first, so the rest of the step can still answer. Without time left it does not start.
    /// </summary>
    public async Task<T> RunPlexTvAsync<T>(Func<CancellationToken, Task<T>> call)
    {
        ArgumentNullException.ThrowIfNull(call);
        Token.ThrowIfCancellationRequested();
        var rest = _limit - PlexTvReserve - _time.GetElapsedTime(_started);
        if (rest <= TimeSpan.Zero)
            throw TooSlow("plex.tv", null);
        using var end = new CancellationTokenSource(rest < PlexTvLimit ? rest : PlexTvLimit, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(Token, end.Token);
        try
        {
            return await call(either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (end.IsCancellationRequested && !_caller.IsCancellationRequested)
        {
            throw TooSlow("plex.tv", e);
        }
    }

    public void Dispose()
    {
        _either.Dispose();
        _end.Dispose();
    }

    internal async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call)
    {
        try
        {
            Token.ThrowIfCancellationRequested();
            return await call(Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (_end.IsCancellationRequested && !_caller.IsCancellationRequested)
        {
            throw TooSlow("Plex", e);
        }
    }

    internal async Task<bool> MoveNextAsync<T>(IAsyncEnumerator<T> list)
    {
        _started = _time.GetTimestamp();
        _end.CancelAfter(_limit);
        var more = await RunAsync(_ => list.MoveNextAsync().AsTask()).ConfigureAwait(false);
        _end.CancelAfter(Timeout.InfiniteTimeSpan);
        return more;
    }

    private static ImportSourceUnavailableException TooSlow(string who, Exception? inner) =>
        new(ImportFailureReason.Unreachable, $"{who} did not answer in time.", inner);
}
