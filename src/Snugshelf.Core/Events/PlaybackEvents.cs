using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;

namespace Snugshelf.Core.Events;

/// <summary>
/// Client-Event <c>session</c> (ARCHITECTURE §7, D30, D35): gestartet, aktiv, ruhend oder beendet mit
/// <see cref="EndReason"/>. Sieht der eigene User und jeder Admin. Sendet das Session-Register (<c>m3-sessions</c>).
/// </summary>
public sealed record SessionClientEvent(Guid UserId, Guid SessionId, Guid ItemId, SessionState State, SessionEndReason? EndReason = null) : IClientEvent
{
    public string EventType => ClientEventTypes.Session;

    public object Data => new { sessionId = SessionId, userId = UserId, itemId = ItemId, state = State, endReason = EndReason };
}

/// <summary>
/// Client-Event <c>progress</c> (D81, M-3): Position einer eigenen Session für andere Tabs und Geräte. Nur der eigene
/// User, Admins sehen Positionen über <c>session</c> und <c>GET /activity</c>. Sendet <c>m3-progress</c>.
/// </summary>
public sealed record ProgressClientEvent(Guid UserId, Guid SessionId, Guid ItemId, long PositionTicks, bool Paused) : IClientEvent
{
    public string EventType => ClientEventTypes.Progress;

    public object Data => new { sessionId = SessionId, itemId = ItemId, positionTicks = PositionTicks, paused = Paused };
}
