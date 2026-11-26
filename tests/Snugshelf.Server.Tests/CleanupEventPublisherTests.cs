using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Data;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Tests;

/// <summary>Lebensende des <see cref="CleanupEventPublisher"/>: nach dem Stopp greift er nicht mehr auf die DB zu.</summary>
public sealed class CleanupEventPublisherTests
{
    [Fact]
    public async Task Stop_ends_a_running_translation_before_it_returns()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var contexts = new BlockingContextFactory();
        await using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<SnugshelfDbContext>>(contexts)
            .BuildServiceProvider();
        var publisher = new CleanupEventPublisher(bus, services, NullLogger<CleanupEventPublisher>.Instance);
        await publisher.StartAsync(TestContext.Current.CancellationToken);

        bus.Publish(new CleanupCandidateChanged(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), CleanupCandidateState.Deleted, null));
        await contexts.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await publisher.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, contexts.InFlight);
    }

    /// <summary>Hält jede Anfrage nach einem Kontext an, bis sie abgebrochen wird, und zählt die laufenden.</summary>
    private sealed class BlockingContextFactory : IDbContextFactory<SnugshelfDbContext>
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
}
