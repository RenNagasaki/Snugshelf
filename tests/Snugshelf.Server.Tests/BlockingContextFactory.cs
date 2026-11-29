using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;

namespace Snugshelf.Server.Tests;

/// <summary>Hält jede Anfrage nach einem Kontext an, bis sie abgebrochen wird, und zählt die laufenden.</summary>
internal sealed class BlockingContextFactory : IDbContextFactory<SnugshelfDbContext>
{
    private int _inFlight;

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int InFlight => Volatile.Read(ref _inFlight);

    public SnugshelfDbContext CreateDbContext() => throw new NotSupportedException();

    public async Task<SnugshelfDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _inFlight);
        try
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }
}
