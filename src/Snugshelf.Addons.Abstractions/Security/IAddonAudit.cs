using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.Security;

/// <summary>
/// Writes security audit entries of the addon's registered kinds (host service), stored as <c>&lt;addonId&gt;:&lt;name&gt;</c>.
/// Since contract 1.8.0 the host adds the client address of the current request, none outside a request; an addon never sees it.
/// </summary>
public interface IAddonAudit
{
    /// <param name="name">A kind registered with <c>AddAuditKind</c>; another name throws <see cref="ArgumentException"/>.</param>
    /// <param name="detail">Extra data of the entry; never secrets.</param>
    /// <param name="userId">The user the entry is about.</param>
    /// <param name="actorId">The user who acted, when it is not <paramref name="userId"/>.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task WriteAsync(string name, JsonObject? detail = null, Guid? userId = null, Guid? actorId = null, CancellationToken cancellationToken = default);
}
