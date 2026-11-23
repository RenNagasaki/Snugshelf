using Snugshelf.Core.Entities;

namespace Snugshelf.Core.Playback;

/// <summary>Zustand einer Session aus Sicht eines Medien-Requests.</summary>
public enum SessionLivenessState
{
    /// <summary>Keine Session mit dieser Id (nie angelegt oder schon gelöscht).</summary>
    Unknown,

    /// <summary>Läuft, Medien-Requests sind erlaubt.</summary>
    Alive,

    /// <summary>Ruhend und über dem Limit (<c>blockedBy=limit</c>, D30): Medien-Requests bekommen 429.</summary>
    Blocked,

    /// <summary>Beendet oder bei dieser Prüfung wegen Idle-Timeout geschlossen (<see cref="SessionEndReason"/>).</summary>
    Ended,
}

/// <summary>Ergebnis von <see cref="ISessionLiveness.CheckAsync"/>. <see cref="UserId"/> ist bei <see cref="SessionLivenessState.Unknown"/> leer.</summary>
public sealed record SessionLiveness(SessionLivenessState State, Guid UserId, SessionEndReason? EndReason)
{
    public static SessionLiveness Unknown { get; } = new(SessionLivenessState.Unknown, Guid.Empty, null);
}

/// <summary>
/// Lebt eine <c>PlaybackSession</c> noch (ARCHITECTURE §7 „Session-Token“, D17)? Nicht beendet, letzte Aktivität jünger
/// als <c>Playback:StreamIdleHours</c>. Abfrage im Speicher (eine Instanz, D26). Ist die Aktivität zu alt, schließt die
/// Prüfung die Session selbst mit <see cref="SessionEndReason.Timeout"/> (wie <c>GET /sessions/{id}</c>). Sie zählt
/// selbst keine Aktivität, das macht der Medien-Request erst nach geprüftem Token. Umsetzung mit den Sessions in M3,
/// bis dahin gibt es nur das Test-Double.
/// </summary>
public interface ISessionLiveness
{
    ValueTask<SessionLiveness> CheckAsync(Guid sessionId, CancellationToken cancellationToken);
}
