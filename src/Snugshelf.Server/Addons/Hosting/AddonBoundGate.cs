namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Guards the context of one transaction while addon code holds services bound to it: calls run one after another (a context
/// allows no parallel use), and after <see cref="CloseAsync"/> none starts any more.
/// </summary>
public sealed class AddonBoundGate
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private volatile bool _closed;

    /// <summary>
    /// Waits for the running call and enters; dispose the result when the database call ended. Calls must not nest: an
    /// inner call would wait for its outer one.
    /// </summary>
    /// <exception cref="InvalidOperationException">The gate is closed.</exception>
    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        ThrowIfClosed();
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (_closed)
        {
            _turn.Release();
            ThrowIfClosed();
        }
        return new Call(_turn);
    }

    /// <summary>Refuses every further call, also the waiting ones, and returns when the running call ended; closing twice is allowed.</summary>
    public async Task CloseAsync()
    {
        _closed = true;
        await _turn.WaitAsync().ConfigureAwait(false);
        _turn.Release();
    }

    private void ThrowIfClosed()
    {
        if (_closed)
            throw new InvalidOperationException("The transaction of this service has ended; its bound services are valid only inside the callback.");
    }

    private sealed class Call(SemaphoreSlim turn) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
                turn.Release();
        }
    }
}
