using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Security;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IAddonAudit"/> of one addon. The client address of the current request goes into the entry as in core entries;
/// a job or timer has none.
/// </summary>
public sealed class AddonAudit(AddonContext context, AddonContributions contributions, ISecurityAudit audit, IHttpContextAccessor accessor,
    AddonDbAccess access) : IAddonAudit
{
    /// <summary>The audit of the same addon on <paramref name="db"/> and its transaction, until <paramref name="gate"/> closes.</summary>
    public AddonAudit Bind(SnugshelfDbContext db, AddonBoundGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return new AddonAudit(context, contributions, audit, accessor, AddonDbAccess.Bound(db, gate));
    }

    public Task WriteAsync(string name, JsonObject? detail = null, Guid? userId = null, Guid? actorId = null, CancellationToken cancellationToken = default)
    {
        access.ThrowIfWriteRefused();
        if (!contributions.AuditKinds.Contains(name, StringComparer.Ordinal))
            throw new ArgumentException($"Audit kind '{name}' is not registered by addon {context.Id}.", nameof(name));
        var entry = new SecurityAuditEntry(SecurityAuditKind.From(context.Id + ":" + name), detail ?? new JsonObject(), userId, actorId,
            accessor.HttpContext?.Connection.RemoteIpAddress?.ToString());
        if (!access.IsBound)
            return audit.WriteAsync(entry, cancellationToken);
        return access.WriteAsync(async db =>
        {
            await SecurityAuditService.WriteAsync(db, entry, context.TimeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);
    }
}
