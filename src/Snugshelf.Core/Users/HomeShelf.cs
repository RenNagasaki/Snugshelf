using Snugshelf.Core.Events;

namespace Snugshelf.Core.Users;

/// <summary>
/// One home shelf (section) of a user (VIEWS.md 8.2 <c>settings/sections</c>): <see cref="Key"/> names the shelf,
/// <see cref="On"/> whether the home page shows it. Keys a client does not know are kept and ignored there.
/// </summary>
public sealed record HomeShelf(string Key, bool On);

/// <summary>
/// Client event <c>home-shelves</c>: the home shelves of <see cref="UserId"/> changed, <see cref="Shelves"/> as
/// <c>GET /users/me/home-shelves</c> returns them (stored list, missing known keys appended). Only the own user.
/// </summary>
public sealed record HomeShelvesChangedEvent(Guid UserId, IReadOnlyList<HomeShelf> Shelves) : IClientEvent
{
    public string EventType => ClientEventTypes.HomeShelves;

    public object Data => new { shelves = Shelves };
}
