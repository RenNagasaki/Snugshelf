using System.Threading.Channels;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Core.Events;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Delivers core domain events to addon subscriptions (ADDONS.md 3 "Domain events"). The bus calls handlers
/// synchronously after the commit; addon handlers are asynchronous, so they run one after another on a queue, each in
/// its own scope of the addon's services and inside <see cref="AddonFailureGuard"/>. Stopped by the shutdown step.
/// </summary>
public sealed class AddonEventDispatcher(AddonRegistry registry, IEventBus bus, AddonFailureGuard guard) : IAsyncDisposable
{
    private readonly Channel<Func<CancellationToken, Task>> _queue =
        Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions { SingleReader = true });

    private readonly CancellationTokenSource _stop = new();
    private readonly List<IDisposable> _subscriptions = [];
    private Task? _consumer;
    private int _stopped;

    /// <summary>Subscribes to the core events that loaded addons listen to; called once after the loader committed them.</summary>
    public void Start()
    {
        if (_consumer is not null)
            throw new InvalidOperationException("The addon event dispatcher runs already.");
        _consumer = Task.Run(ConsumeAsync);
        _subscriptions.Add(bus.Subscribe<ItemPurged>(e => Dispatch(new AddonItemPurged(e.ItemIds, e.LibraryId))));
        _subscriptions.Add(bus.Subscribe<LibraryDeleted>(e => Dispatch(new AddonLibraryDeleted(e.LibraryId))));
        _subscriptions.Add(bus.Subscribe<UserDeleted>(e => Dispatch(new AddonUserDeleted(e.UserId))));
        _subscriptions.Add(bus.Subscribe<ItemIdentityChanged>(e => Dispatch(new AddonItemIdentityChanged(e.LibraryId, e.ItemIds))));
    }

    private void Dispatch<TEvent>(TEvent domainEvent)
        where TEvent : class
    {
        foreach (var addon in registry.Addons)
        {
            foreach (var subscription in addon.Contributions.EventSubscriptions.Where(s => s.EventType == typeof(TEvent)))
            {
                var handlerType = subscription.HandlerType;
                _queue.Writer.TryWrite(ct => guard.RunAsync(addon.Id, $"{typeof(TEvent).Name} handler {handlerType.Name}", async () =>
                {
                    await using var scope = addon.Services.CreateAsyncScope();
                    var handler = (IAddonEventHandler<TEvent>)scope.ServiceProvider.GetRequiredService(handlerType);
                    await handler.HandleAsync(domainEvent, ct).ConfigureAwait(false);
                }, ct));
            }
        }
    }

    private async Task ConsumeAsync()
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
                await work(_stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Stopping: queued deliveries are dropped like the handlers of a stopping host.
        }
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0)
            return;
        foreach (var subscription in _subscriptions)
            subscription.Dispose();
        _queue.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_consumer is not null)
            await _consumer.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _stop.Dispose();
    }
}
