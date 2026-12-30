using Snugshelf.Addons.Abstractions;

namespace Snugshelf.Addons.Arr;

/// <summary>What the host is waiting for; it decides how long the addon may take (<see cref="ArrBudget.LimitOf"/>).</summary>
internal enum ArrCallKind
{
    /// <summary>Snapshot, resolve, monitored, entry files, delete, action, entry removal, send, entry states, queue, holdings (host limit 2 min).</summary>
    Work,

    /// <summary>The added dates of a scan (host limit 15 min).</summary>
    Dates,

    /// <summary>Library coverage and advanced options, which a user waits for (host limit 15 s).</summary>
    Options,
}

/// <summary>
/// Ends the addon's work shortly before the host's limit, so a slow *arr is an outage (<see cref="ArrErrors.Unreachable"/>) and
/// never <c>addon.handler_failed</c>. Runs on the clock of <see cref="AddonContext"/>. The operations have no budget.
/// </summary>
internal sealed class ArrBudget(AddonContext context)
{
    private static readonly TimeSpan LastMoment = TimeSpan.FromSeconds(1);

    public static TimeSpan LimitOf(ArrCallKind kind) => kind switch
    {
        ArrCallKind.Work => TimeSpan.FromSeconds(105),
        ArrCallKind.Dates => TimeSpan.FromMinutes(14),
        ArrCallKind.Options => TimeSpan.FromSeconds(14),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The end of <see cref="ArrBudgetScope.RunInRestAsync"/>, counted from the start: one second before the host's limit.</summary>
    public static TimeSpan RestLimitOf(ArrCallKind kind) => kind switch
    {
        ArrCallKind.Work => TimeSpan.FromMinutes(2) - LastMoment,
        ArrCallKind.Dates => TimeSpan.FromMinutes(15) - LastMoment,
        ArrCallKind.Options => TimeSpan.FromSeconds(15) - LastMoment,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>A budget that starts now, for work of several calls. <paramref name="caller"/> is the token of the host.</summary>
    public ArrBudgetScope Start(ArrCallKind kind, CancellationToken caller) => new(kind, context.TimeProvider, caller);

    /// <summary>One call as the whole work.</summary>
    public async Task<T> RunAsync<T>(ArrCallKind kind, Func<CancellationToken, Task<T>> call, CancellationToken caller)
    {
        using var scope = Start(kind, caller);
        return await scope.RunAsync(call).ConfigureAwait(false);
    }
}

/// <summary>One running budget; its members may be used by parallel calls.</summary>
internal sealed class ArrBudgetScope : IDisposable
{
    private readonly ArrCallKind _kind;
    private readonly TimeProvider _time;
    private readonly CancellationToken _caller;
    private readonly long _started;
    private readonly CancellationTokenSource _end;
    private readonly CancellationTokenSource _either;

    internal ArrBudgetScope(ArrCallKind kind, TimeProvider time, CancellationToken caller)
    {
        _kind = kind;
        _time = time;
        _caller = caller;
        _started = time.GetTimestamp();
        _end = new CancellationTokenSource(ArrBudget.LimitOf(kind), time);
        _either = CancellationTokenSource.CreateLinkedTokenSource(caller, _end.Token);
    }

    /// <summary>The time is over. A partial result found so far may still be returned.</summary>
    public bool Ended => _end.IsCancellationRequested;

    /// <summary>
    /// <paramref name="call"/> must observe the token it gets, which ends with the budget or the caller. The end of the budget is an
    /// <see cref="ArrApiException"/> with <see cref="ArrErrors.Unreachable"/>, also for a call begun after it; a cancelled caller
    /// stays a cancellation. Results and other failures pass unchanged.
    /// </summary>
    public Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call) => RunAsync(call, _either.Token, _end.Token);

    /// <summary>
    /// Like <see cref="RunAsync{T}(Func{CancellationToken, Task{T}})"/>, but until <see cref="ArrBudget.RestLimitOf"/>: the one last
    /// look whether something *arr was asked for has happened after all.
    /// </summary>
    public async Task<T> RunInRestAsync<T>(Func<CancellationToken, Task<T>> call)
    {
        var rest = ArrBudget.RestLimitOf(_kind) - _time.GetElapsedTime(_started);
        using var end = new CancellationTokenSource(rest > TimeSpan.Zero ? rest : TimeSpan.Zero, _time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(_caller, end.Token);
        return await RunAsync(call, either.Token, end.Token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _either.Dispose();
        _end.Dispose();
    }

    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken either, CancellationToken end)
    {
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            either.ThrowIfCancellationRequested();
            return await call(either).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (end.IsCancellationRequested && !_caller.IsCancellationRequested)
        {
            throw new ArrApiException(ArrErrors.Unreachable, "The instance did not answer in time.", e);
        }
    }
}
