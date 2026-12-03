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

    [Fact]
    public async Task Stop_right_after_start_ends_the_loop_without_an_exception()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        await using var services = new ServiceCollection().BuildServiceProvider();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var rounds = 0;
        while (rounds < 1000 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            var publisher = new CleanupEventPublisher(bus, services, NullLogger<CleanupEventPublisher>.Instance);
            await publisher.StartAsync(TestContext.Current.CancellationToken);
            await publisher.StopAsync(TestContext.Current.CancellationToken);
            rounds++;
        }
        var forwarded = 0;
        using var probe = bus.Subscribe<CleanupRunClientEvent>(_ => forwarded++);
        bus.Publish(new CleanupRunChanged(Guid.CreateVersion7(), null, CleanupRunState.Running, null, 0, 0));

        Assert.Equal(0, forwarded);
    }
}
