using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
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
    IItemVisibilityCache visibility,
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

    /// <summary>Sperren (§7): <c>Disabled</c> plus neue Generation, damit enden alle Anmeldungen und Event-Streams.</summary>
    public AuthChange DisableUser(SnugshelfDbContext db, User user, SecurityAuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(user);
        user.Disabled = true;
        user.DisabledAt = time.GetUtcNow();
        return RaiseGeneration(db, user, audit);
    }

    /// <summary>Entsperren (§7): ohne neue Generation, der User meldet sich neu an. Der Cache-Eintrag wird verworfen.</summary>
    public AuthChange EnableUser(SnugshelfDbContext db, User user, SecurityAuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(audit);
        user.Disabled = false;
        user.DisabledAt = null;
        SecurityAuditService.Add(db, audit, time.GetUtcNow());
        return new AuthChange(this, user.Id, null, GenerationRaised: false);
    }

    /// <summary>
    /// Rollenwechsel (D43): Herabstufen erhöht die Generation, sonst behielte das Access-Token bis zu 15 min die
    /// Admin-Rolle. Hochstufen wirkt ab dem nächsten Refresh.
    /// </summary>
    public AuthChange ChangeRole(SnugshelfDbContext db, User user, UserRole role, SecurityAuditEntry audit)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(audit);
        var demoted = user.Role == UserRole.Admin && role != UserRole.Admin;
        user.Role = role;
        if (demoted)
            return RaiseGeneration(db, user, audit);
        SecurityAuditService.Add(db, audit, time.GetUtcNow());
        return new AuthChange(this, user.Id, null, GenerationRaised: false);
    }

    /// <summary>Der User wird gelöscht: nach dem Commit wie eine neue Generation (Cache, Klartext, Event-Streams).</summary>
    public AuthChange UserDeleted(Guid userId) => new(this, userId, null, GenerationRaised: true);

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

    /// <summary>
    /// Massen-Änderung (D33 <c>revokeLogins</c>): erhöht die Generation aller User per <c>ExecuteUpdate</c>. Das
    /// schreibt sofort, der Aufrufer hält deshalb eine Transaktion offen, in der auch das Audit landet. Nach dem Commit
    /// <see cref="AllUsersChange.Committed"/>: leert den ganzen Cache (§7) und schließt alle Event-Streams.
    /// M3 beendet hier in derselben Transaktion alle offenen Sessions (D41).
    /// </summary>
    public async Task<AllUsersChange> RaiseAllGenerationsAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var count = await RaiseAllGenerationsInDatabaseAsync(db, cancellationToken).ConfigureAwait(false);
        return new AllUsersChange(this, count);
    }

    /// <summary>
    /// Nur der DB-Teil von <see cref="RaiseAllGenerationsAsync"/>, für das CLI <c>keys rotate --now</c> bei gestopptem
    /// Server (kein Cache im Speicher, D45). <c>Version</c> steigt mit, wie beim Speichern über den Kontext.
    /// </summary>
    public static Task<int> RaiseAllGenerationsInDatabaseAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Users.ExecuteUpdateAsync(s => s
            .SetProperty(u => u.TokenGeneration, u => u.TokenGeneration + 1)
            .SetProperty(u => u.Version, u => u.Version + 1), cancellationToken);
    }

    internal void ApplyAll()
    {
        reuse.Clear();
        cache.Clear();
        visibility.InvalidateAll();
        events.CloseAll();
    }

    internal void Apply(AuthChange change)
    {
        if (change.DeviceId is { } deviceId)
            reuse.RemoveDevice(deviceId);
        if (change.GenerationRaised)
            reuse.RemoveUser(change.UserId);
        cache.Invalidate(change.UserId);
        // Rolle, Sperre, Löschen: auch die Sicht auf Items (VisibleItemsFor) ist neu zu lesen.
        visibility.InvalidateUser(change.UserId);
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

/// <summary>Vorgemerkte Massen-Änderung, <see cref="Committed"/> genau nach dem Commit aufrufen.</summary>
public sealed record AllUsersChange(AuthRevocation Owner, int Users)
{
    public void Committed() => Owner.ApplyAll();
}
