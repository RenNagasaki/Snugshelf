namespace Snugshelf.Core.Events;

/// <summary>
/// Client event <c>user-blocks</c> (VIEWS.md 8.2): <see cref="UserId"/> blocked (<see cref="Blocked"/> true) or unblocked
/// <see cref="OtherUserId"/>; clients reload the block list, reviews, recommendations and notifications. Only the own user.
/// </summary>
public sealed record UserBlocksChangedEvent(Guid UserId, Guid OtherUserId, bool Blocked) : IClientEvent
{
    public string EventType => ClientEventTypes.UserBlocks;

    public object Data => new { userId = OtherUserId, blocked = Blocked };
}
