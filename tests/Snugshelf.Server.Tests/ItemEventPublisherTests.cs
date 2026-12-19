using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Events;
using Snugshelf.Data;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Tests;

/// <summary>Lebensende des <see cref="ItemEventPublisher"/>: nach dem Stopp greift er nicht mehr auf die DB zu.</summary>
public sealed class ItemEventPublisherTests
{
    public static TheoryData<string> DomainEvents => ["scanned", "changed", "merged"];

    [Theory]
    [MemberData(nameof(DomainEvents))]
    public async Task Stop_ends_a_running_translation_before_it_returns(string kind)
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var contexts = new BlockingContextFactory();
        await using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<SnugshelfDbContext>>(contexts)
            .BuildServiceProvider();
        var publisher = new ItemEventPublisher(bus, services, NullLogger<ItemEventPublisher>.Instance);
        await publisher.StartAsync(TestContext.Current.CancellationToken);

        Publish(bus, kind, Guid.CreateVersion7(), Guid.CreateVersion7());
        await contexts.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await publisher.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, contexts.InFlight);
    }

    [Fact]
    public async Task Events_after_stop_open_no_context()
    {
        var bus = new InProcessEventBus(NullLogger<InProcessEventBus>.Instance);
        var contexts = new BlockingContextFactory();
        await using var services = new ServiceCollection()
            .AddSingleton<IDbContextFactory<SnugshelfDbContext>>(contexts)
            .BuildServiceProvider();
        var publisher = new ItemEventPublisher(bus, services, NullLogger<ItemEventPublisher>.Instance);
        await publisher.StartAsync(TestContext.Current.CancellationToken);
        await publisher.StopAsync(TestContext.Current.CancellationToken);

        Publish(bus, "scanned", Guid.CreateVersion7(), Guid.CreateVersion7());

        Assert.False(contexts.Entered.Task.IsCompleted);
    }

    private static void Publish(InProcessEventBus bus, string kind, Guid libraryId, Guid itemId)
    {
        switch (kind)
        {
            case "scanned":
                bus.Publish(new ItemsScanned(libraryId, [itemId]));
                break;
            case "changed":
                bus.Publish(new ItemsChanged(libraryId, [itemId]));
                break;
            default:
                bus.Publish(new ItemsMerged(libraryId, [new MergedItem(Guid.CreateVersion7(), itemId)]));
                break;
        }
    }
}
