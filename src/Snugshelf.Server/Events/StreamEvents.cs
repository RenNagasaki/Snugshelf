using Snugshelf.Core.Events;

namespace Snugshelf.Server.Events;

/// <summary>Daten von <c>resync</c>: Der Client verwirft seinen Stand und lädt neu.</summary>
public sealed record ResyncData(string Reason);

/// <summary>Daten von <c>server-updated</c>: die jetzt laufende Version (wie <c>/system/info</c>).</summary>
public sealed record ServerUpdatedData(string Version);

/// <summary>Nur für eine Verbindung erzeugt, nie über den Bus (sie hängen an der <c>Last-Event-ID</c> des Clients).</summary>
internal sealed record ResyncEvent(ResyncData Payload) : IClientEvent
{
    public const string UnknownEventId = "unknown-event-id";
    public const string Overflow = "overflow";

    public string EventType => ClientEventTypes.Resync;

    public object Data => Payload;
}

internal sealed record ServerUpdatedEvent(ServerUpdatedData Payload) : IClientEvent
{
    public string EventType => ClientEventTypes.ServerUpdated;

    public object Data => Payload;
}
