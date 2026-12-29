namespace Snugshelf.Addons.YouTube;

/// <summary>
/// The requests to YouTube on their way: one per user and subject for all callers that wait. A caller that gives up ends only
/// its own wait; the load goes on and its answer is kept for the next caller. Failures are never kept.
/// </summary>
internal sealed class YouTubeLoads
{
    private readonly record struct Key(Guid UserId, string Name, string Id);

    private readonly Lock _gate = new();
    private readonly Dictionary<Key, object> _running = [];

    /// <summary>
    /// What <paramref name="cached"/> has, else the answer of the load on its way, else of a new <paramref name="load"/>.
    /// <paramref name="keep"/> gets a success unless the user was forgotten meanwhile.
    /// </summary>
    /// <param name="userId">Whose access token the load uses, <see cref="Guid.Empty"/> without one.</param>
    public async Task<YouTubeResult<T>> GetAsync<T>(Guid userId, string name, string id, Func<T?> cached, Func<Task<YouTubeResult<T>>> load, Action<T> keep,
        CancellationToken cancellationToken)
        where T : class
    {
        var key = new Key(userId, name, id);
        Lazy<Task<YouTubeResult<T>>> running;
        lock (_gate)
        {
            if (cached() is { } value)
                return YouTubeResult<T>.Ok(value);
            cancellationToken.ThrowIfCancellationRequested();
            if (_running.TryGetValue(key, out var known))
            {
                running = (Lazy<Task<YouTubeResult<T>>>)known;
            }
            else
            {
                Lazy<Task<YouTubeResult<T>>>? own = null;
                own = new Lazy<Task<YouTubeResult<T>>>(() => RunAsync(key, own!, load, keep));
                _running[key] = running = own;
            }
        }
        return await running.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs <paramref name="drop"/> and cuts off the user's loads: nobody joins them any more and their answers are not kept.</summary>
    public void Forget(Guid userId, Action drop)
    {
        ArgumentNullException.ThrowIfNull(drop);
        lock (_gate)
        {
            foreach (var key in _running.Keys.Where(k => k.UserId == userId).ToList())
                _running.Remove(key);
            drop();
        }
    }

    private async Task<YouTubeResult<T>> RunAsync<T>(Key key, object own, Func<Task<YouTubeResult<T>>> load, Action<T> keep)
        where T : class
    {
        try
        {
            var result = await load().ConfigureAwait(false);
            lock (_gate)
            {
                if (result.IsOk && IsCurrent(key, own))
                    keep(result.Value!);
            }
            return result;
        }
        finally
        {
            lock (_gate)
            {
                if (IsCurrent(key, own))
                    _running.Remove(key);
            }
        }
    }

    private bool IsCurrent(Key key, object own) => _running.TryGetValue(key, out var running) && ReferenceEquals(running, own);
}
