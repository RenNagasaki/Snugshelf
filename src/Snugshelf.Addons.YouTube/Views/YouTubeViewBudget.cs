namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The time one view document gives YouTube, shared by all its lists: the host cuts a view call at 5 seconds. A list without
/// an answer in time is <see cref="YouTubeErrors.Unreachable"/>. Only this document stops waiting; the load goes on for others
/// (<see cref="YouTubeLoads"/>) and nothing remembers the end of the budget.
/// </summary>
internal sealed class YouTubeViewBudget : IDisposable
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    private readonly CancellationToken _caller;
    private readonly CancellationTokenSource _end;
    private readonly CancellationTokenSource _either;

    public YouTubeViewBudget(TimeProvider time, CancellationToken caller)
    {
        _caller = caller;
        _end = new CancellationTokenSource(Limit, time);
        _either = CancellationTokenSource.CreateLinkedTokenSource(caller, _end.Token);
    }

    /// <exception cref="OperationCanceledException">The caller itself gave up.</exception>
    public async Task<YouTubeResult<T>> AskAsync<T>(Func<CancellationToken, Task<YouTubeResult<T>>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        try
        {
            return await ask(_either.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_end.IsCancellationRequested && !_caller.IsCancellationRequested)
        {
            return YouTubeResult<T>.Fail(502, YouTubeErrors.Unreachable);
        }
    }

    public void Dispose()
    {
        _either.Dispose();
        _end.Dispose();
    }
}
