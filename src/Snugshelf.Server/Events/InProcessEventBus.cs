using System.Collections.Immutable;
using Snugshelf.Core.Events;

namespace Snugshelf.Server.Events;

/// <summary>In-process Bus (ARCHITECTURE §3). Handler laufen synchron, ein Fehler wird geloggt und hält die übrigen nicht auf.</summary>
public sealed partial class InProcessEventBus(ILogger<InProcessEventBus> logger) : IEventBus
{
    private ImmutableList<Subscription> _subscriptions = [];

    public void Publish(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        foreach (var subscription in _subscriptions)
        {
            if (!subscription.EventType.IsInstanceOfType(domainEvent))
                continue;
            try
            {
                subscription.Handler(domainEvent);
            }
#pragma warning disable CA1031 // Ein fehlerhafter Empfänger darf weder den Absender noch die anderen Empfänger treffen.
            catch (Exception e)
#pragma warning restore CA1031
            {
                LogHandlerFailed(logger, e, domainEvent.GetType().Name);
            }
        }
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(typeof(TEvent), e => handler((TEvent)e));
        ImmutableInterlocked.Update(ref _subscriptions, list => list.Add(subscription));
        return new Unsubscriber(this, subscription);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Event handler for {EventType} failed")]
    private static partial void LogHandlerFailed(ILogger logger, Exception exception, string eventType);

    private sealed record Subscription(Type EventType, Action<IDomainEvent> Handler);

    private sealed class Unsubscriber(InProcessEventBus bus, Subscription subscription) : IDisposable
    {
        public void Dispose() => ImmutableInterlocked.Update(ref bus._subscriptions, list => list.Remove(subscription));
    }
}
