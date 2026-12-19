namespace Snugshelf.Core.Events;

/// <summary>Marker für Domain-Events (ARCHITECTURE §3): Module sprechen über Events statt über Setter-Verdrahtung.</summary>
public interface IDomainEvent;

/// <summary>
/// In-process Event-Bus (eine Instanz, D26). <see cref="Publish"/> ruft die Handler synchron der Reihe nach auf,
/// ein Handler tut deshalb nur Kurzes (z. B. in eine Queue stellen). Ein Fehler in einem Handler erreicht weder den
/// Absender noch die übrigen Handler. Veröffentlicht wird erst nach dem Commit, nie davor.
/// </summary>
public interface IEventBus
{
    void Publish(IDomainEvent domainEvent);

    /// <summary>Meldet <paramref name="handler"/> für jedes Event an, das <typeparamref name="TEvent"/> ist. Dispose meldet ab.</summary>
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent;
}
