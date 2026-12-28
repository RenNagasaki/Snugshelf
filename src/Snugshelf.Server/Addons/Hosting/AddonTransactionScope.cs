namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Marks the flow of an addon callback that runs inside an open database transaction (<c>IAddonTransactions</c>,
/// <c>OnUserDeleting</c>). A host service that writes outside that transaction calls <see cref="ThrowIfActive"/>, because
/// on SQLite its write would wait for the transaction that waits for the callback. A service bound to the transaction never
/// calls it.
/// </summary>
public static class AddonTransactionScope
{
    private static readonly AsyncLocal<Scope?> Current = new();

    /// <summary>
    /// Opens a scope for the current flow and everything it starts, until the result is disposed. Enter it in the async
    /// method that awaits the callback: the caller of that method never sees the scope.
    /// </summary>
    public static IDisposable Enter()
    {
        var scope = new Scope(Current.Value);
        Current.Value = scope;
        return scope;
    }

    /// <exception cref="InvalidOperationException">The call comes from inside a transaction callback.</exception>
    public static void ThrowIfActive()
    {
        for (var scope = Current.Value; scope is not null; scope = scope.Outer)
        {
            if (scope.IsOpen)
                throw new InvalidOperationException(
                    "This service writes outside the open transaction; inside the callback use the services the callback was given.");
        }
    }

    // The flows a callback started keep their copy of the AsyncLocal, so the end is noted in the shared object.
    private sealed class Scope(Scope? outer) : IDisposable
    {
        private volatile bool _closed;

        public Scope? Outer { get; } = outer;

        public bool IsOpen => !_closed;

        public void Dispose()
        {
            _closed = true;
            if (ReferenceEquals(Current.Value, this))
                Current.Value = Outer;
        }
    }
}
