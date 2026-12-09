namespace Snugshelf.Core.Events;

/// <summary>Client event <c>sidebar-order</c>: the stored sidebar order of <see cref="UserId"/> (D150). Only the own user.</summary>
public sealed record SidebarOrderChangedEvent(Guid UserId, IReadOnlyList<string> Order) : IClientEvent
{
    public string EventType => ClientEventTypes.SidebarOrder;

    public object Data => new { order = Order };
}
