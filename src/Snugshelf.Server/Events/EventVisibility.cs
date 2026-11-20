using Snugshelf.Core.Events;

namespace Snugshelf.Server.Events;

/// <summary>
/// Entscheidet je Event, wer es sieht (ARCHITECTURE §7 „Sichtbarkeit von Events“). Jedes Event läuft vor der
/// Auslieferung hier durch, auch <c>resync</c> und <c>server-updated</c>. Je Typ ist ein Empfänger-Test Pflicht (§10).
/// </summary>
public interface IEventVisibility
{
    bool CanSee(EventSubscriber subscriber, IClientEvent clientEvent);
}

public sealed class EventVisibility : IEventVisibility
{
    public bool CanSee(EventSubscriber subscriber, IClientEvent clientEvent)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        ArgumentNullException.ThrowIfNull(clientEvent);
        return clientEvent.EventType switch
        {
            ClientEventTypes.Notice or ClientEventTypes.Job => subscriber.IsAdmin,
            ClientEventTypes.ServerUpdated or ClientEventTypes.Resync => true,
            // Ein Typ ohne Regel geht an niemanden: lieber ein fehlendes Event als ein fremdes.
            _ => false,
        };
    }
}
