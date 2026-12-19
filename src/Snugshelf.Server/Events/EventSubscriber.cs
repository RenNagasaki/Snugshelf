using System.Security.Claims;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Events;

/// <summary>Empfänger eines Event-Streams, beim Verbindungsaufbau aus dem angemeldeten User gelesen (D17).</summary>
public sealed record EventSubscriber(Guid UserId, bool IsAdmin)
{
    /// <summary><c>null</c>, wenn der Principal keinen gültigen <c>sub</c> trägt.</summary>
    public static EventSubscriber? From(ClaimsPrincipal user)
    {
        var id = SnugshelfClaims.UserId(user);
        return id is null ? null : new EventSubscriber(id.Value, SnugshelfClaims.IsAdmin(user));
    }
}
