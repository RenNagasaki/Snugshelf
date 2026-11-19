using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Die einzige Stelle, die <see cref="User.TokenGeneration"/> erhöht oder ein Device widerruft (ARCHITECTURE §7,
/// D41, D45, D56). Die Änderung samt Audit-Zeile landet im Kontext des Aufrufers. Nach dessen Commit ruft er
/// <see cref="AuthChange.Committed"/>: Erst dann wird der Cache verworfen, der Klartext des Nachfolgers aus dem
/// Speicher gelöscht und es werden die Event-Streams des Users geschlossen. Ein Rollback lässt alles unberührt.
/// M3 hängt hier das Beenden der Sessions in derselben Transaktion ein (D41).
/// </summary>
public sealed class AuthRevocation(
    IUserAuthStateCache cache,
    RefreshReuseCache reuse,
    EventHub events,
    IServiceProvider services,
    TimeProvider time)
{
    /// <summary>Erhöht die Generation und schreibt <paramref name="audit"/> in den Kontext (noch ohne Speichern).</summary>
    public AuthChange RaiseGeneration(SnugshelfDbContext db, User user, SecurityAuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(audit);
        user.TokenGeneration++;
        SecurityAuditService.Add(db, audit, time.GetUtcNow());
        return new AuthChange(this, user.Id, null, GenerationRaised: true);
    }

    /// <summary>
    /// Sperrt ein Device (Logout, Reuse-Erkennung, später Widerruf in M5): <c>AccessRevokedAt</c> = jetzt, alle seine
    /// Refresh-Tokens widerrufen. Noch ohne Speichern.
    /// </summary>
    public async Task<AuthChange> RevokeDeviceAsync(SnugshelfDbContext db, Device device, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(device);
        var now = time.GetUtcNow();
        device.AccessRevokedAt = now;
        var tokens = await db.RefreshTokens.Where(t => t.DeviceId == device.Id && t.RevokedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var token in tokens)
            token.RevokedAt = now;
        return new AuthChange(this, device.UserId, device.Id, GenerationRaised: false);
    }

    /// <summary>Erhöht die Generation in einer eigenen Transaktion. <c>false</c>, wenn es den User nicht gibt.</summary>
    public async Task<bool> RaiseGenerationAsync(Guid userId, SecurityAuditEntry audit, CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.FindAsync([userId], cancellationToken).ConfigureAwait(false);
        if (user is null)
            return false;
        var change = RaiseGeneration(db, user, audit);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        change.Committed();
        return true;
    }

    internal void Apply(AuthChange change)
    {
        if (change.DeviceId is { } deviceId)
            reuse.RemoveDevice(deviceId);
        if (change.GenerationRaised)
            reuse.RemoveUser(change.UserId);
        cache.Invalidate(change.UserId);
        // D17: Bei neuer Generation (dazu zählt auch die Sperre) schließt der Server offene Event-Streams.
        if (change.GenerationRaised)
            events.CloseUser(change.UserId);
    }
}

/// <summary>Eine vorgemerkte Änderung. <see cref="Committed"/> genau nach dem erfolgreichen Speichern aufrufen.</summary>
public sealed record AuthChange(AuthRevocation Owner, Guid UserId, Guid? DeviceId, bool GenerationRaised)
{
    public void Committed() => Owner.Apply(this);
}
