using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// The database side of an addon's host service: <see cref="Own"/> opens a context per call and refuses writes inside
/// <see cref="AddonTransactionScope"/>; <see cref="Bound"/> works on the context and transaction of a callback, each call
/// through its <see cref="AddonBoundGate"/>. Calls must not nest.
/// </summary>
public sealed class AddonDbAccess
{
    private readonly IDbContextFactory<SnugshelfDbContext>? _contexts;
    private readonly SnugshelfDbContext? _bound;
    private readonly AddonBoundGate? _gate;

    private AddonDbAccess(IDbContextFactory<SnugshelfDbContext>? contexts, SnugshelfDbContext? bound, AddonBoundGate? gate)
    {
        _contexts = contexts;
        _bound = bound;
        _gate = gate;
    }

    public static AddonDbAccess Own(IDbContextFactory<SnugshelfDbContext> contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        return new AddonDbAccess(contexts, null, null);
    }

    /// <param name="db">The context of the open transaction.</param>
    /// <param name="gate"><c>null</c> only for the store of the core callbacks that existed before contract 1.8.0.</param>
    public static AddonDbAccess Bound(SnugshelfDbContext db, AddonBoundGate? gate)
    {
        ArgumentNullException.ThrowIfNull(db);
        return new AddonDbAccess(null, db, gate);
    }

    public bool IsBound => _bound is not null;

    /// <exception cref="InvalidOperationException">Not bound, and the call comes from inside a transaction callback.</exception>
    public void ThrowIfWriteRefused()
    {
        if (!IsBound)
            AddonTransactionScope.ThrowIfActive();
    }

    public async Task<T> ReadAsync<T>(Func<SnugshelfDbContext, Task<T>> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (_bound is not null)
        {
            using var entered = _gate is null ? null : await _gate.EnterAsync(cancellationToken).ConfigureAwait(false);
            return await call(_bound).ConfigureAwait(false);
        }
        await using var db = await _contexts!.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await call(db).ConfigureAwait(false);
    }

    public Task<T> WriteAsync<T>(Func<SnugshelfDbContext, Task<T>> call, CancellationToken cancellationToken)
    {
        ThrowIfWriteRefused();
        return ReadAsync(call, cancellationToken);
    }
}
