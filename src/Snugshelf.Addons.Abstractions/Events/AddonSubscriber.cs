namespace Snugshelf.Addons.Abstractions.Events;

/// <summary>A connected <c>/events</c> subscriber as a client event visibility rule sees it.</summary>
public sealed record AddonSubscriber(Guid UserId, bool IsAdmin);
