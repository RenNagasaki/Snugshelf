namespace Snugshelf.Server.Events;

/// <summary>Takt des Event-Streams. Fest im Produkt (kein Eintrag in §9), nur die Tests kürzen ihn.</summary>
public sealed class EventStreamOptions
{
    /// <summary>Heartbeat-Kommentar gegen Idle-Timeouts von Proxys (z. B. ~100 s bei Cloudflare), ARCHITECTURE §7.</summary>
    public static readonly TimeSpan DefaultHeartbeatInterval = TimeSpan.FromSeconds(15);

    public TimeSpan HeartbeatInterval { get; set; } = DefaultHeartbeatInterval;
}
