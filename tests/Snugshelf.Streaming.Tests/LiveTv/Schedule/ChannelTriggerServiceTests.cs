using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Snugshelf.Core.Events;
using Snugshelf.Streaming.LiveTv.Schedule.Triggers;

namespace Snugshelf.Streaming.Tests.LiveTv.Schedule;

public class ChannelTriggerServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_second_stop_while_the_first_unsubscribes_releases_every_subscription_once()
    {
        var bus = new RecordingBus();
        using var queue = new ChannelTriggerQueue();
        using var services = new ServiceCollection().BuildServiceProvider();
        using var processor = new ChannelTriggerProcessor(queue, services, TimeProvider.System, NullLogger<ChannelTriggerProcessor>.Instance);
        using var service = new ChannelTriggerService(bus, queue, processor, TimeProvider.System);
        await service.StartAsync(Ct);
        // WebApplicationFactory stops the host from its dispose and from Program's own shutdown at the same time.
        bus.Subscriptions[0].OnDispose = () => service.StopAsync(Ct).GetAwaiter().GetResult();

        await service.StopAsync(Ct);
        service.Dispose();

        Assert.Equal(5, bus.Subscriptions.Count);
        Assert.All(bus.Subscriptions, s => Assert.Equal(1, s.DisposeCount));
    }

    private sealed class RecordingBus : IEventBus
    {
        public List<RecordingSubscription> Subscriptions { get; } = [];

        public void Publish(IDomainEvent domainEvent)
        {
        }

        public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent
        {
            var subscription = new RecordingSubscription();
            Subscriptions.Add(subscription);
            return subscription;
        }
    }

    private sealed class RecordingSubscription : IDisposable
    {
        public Action? OnDispose { get; set; }

        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
            var onDispose = OnDispose;
            OnDispose = null;
            onDispose?.Invoke();
        }
    }
}
