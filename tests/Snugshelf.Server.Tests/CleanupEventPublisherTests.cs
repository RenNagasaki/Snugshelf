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
}
