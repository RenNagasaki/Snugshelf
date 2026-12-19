using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;
using Snugshelf.Data.Security;
using Snugshelf.Server.Events;

namespace Snugshelf.Server.Auth;

/// <summary>
/// Die einzige Stelle, die <see cref="User.TokenGeneration"/> erhöht oder ein Device widerruft (ARCHITECTURE §7,
/// D41, D45, D56). Die Änderung samt Audit-Zeile landet im Kontext des Aufrufers, ebenso die Folgen der Module über
/// <see cref="IGenerationRaisedStep"/> (D81, B-5: z. B. Sessions beenden). Nach dessen Commit ruft er
/// <see cref="AuthChange.Committed"/>: Erst dann wird der Cache verworfen, der Klartext des Nachfolgers aus dem
/// Speicher gelöscht, es werden die Event-Streams des Users geschlossen und die beendeten Sessions ans Register gemeldet
/// (<see cref="SnugshelfDbContext.SessionEndings"/>, B-4). Ein Rollback lässt alles unberührt.
/// </summary>
public sealed class AuthRevocation(
    IUserAuthStateCache cache,
    IItemVisibilityCache visibility,
    RefreshReuseCache reuse,
    EventHub events,
    IEnumerable<IGenerationRaisedStep> steps,
    ISessionRegistry sessions,
    IServiceProvider services,
    TimeProvider time)
{
    private readonly IReadOnlyList<IGenerationRaisedStep> _steps = Ordered(steps);

    /// <summary>
    /// Erhöht die Generation, schreibt <paramref name="audit"/> und die Folgen der Module in den Kontext (noch ohne
    /// Speichern). <paramref name="exceptDeviceId"/>: Dieses Device bleibt angemeldet (eigener Passwortwechsel).
    /// </summary>
    public async Task<AuthChange> RaiseGenerationAsync(SnugshelfDbContext db, User user, SecurityAuditEntry audit, CancellationToken cancellationToken,
        Guid? exceptDeviceId = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(audit);
        user.TokenGeneration++;
        SecurityAuditService.Add(db, audit, time.GetUtcNow());
        await RunStepsAsync(db, RevocationScope.User(user.Id, exceptDeviceId), _steps, cancellationToken).ConfigureAwait(false);
        return new AuthChange(this, user.Id, null, GenerationRaised: true, db.SessionEndings);
    }

    /// <summary>Sperren (§7): <c>Disabled</c> plus neue Generation, damit enden alle Anmeldungen und Event-Streams.</summary>
    public Task<AuthChange> DisableUserAsync(SnugshelfDbContext db, User user, SecurityAuditEntry audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        user.Disabled = true;
        user.DisabledAt = time.GetUtcNow();
        return RaiseGenerationAsync(db, user, audit, cancellationToken);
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
        return new AuthChange(this, user.Id, null, GenerationRaised: false, db.SessionEndings);
    }

    /// <summary>
    /// Rollenwechsel (D43): Herabstufen erhöht die Generation, sonst behielte das Access-Token bis zu 15 min die
    /// Admin-Rolle. Hochstufen wirkt ab dem nächsten Refresh.
    /// </summary>
    public Task<AuthChange> ChangeRoleAsync(SnugshelfDbContext db, User user, UserRole role, SecurityAuditEntry audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(audit);
        var demoted = user.Role == UserRole.Admin && role != UserRole.Admin;
        user.Role = role;
        if (demoted)
            return RaiseGenerationAsync(db, user, audit, cancellationToken);
        SecurityAuditService.Add(db, audit, time.GetUtcNow());
        return Task.FromResult(new AuthChange(this, user.Id, null, GenerationRaised: false, db.SessionEndings));
    }

    /// <summary>
    /// Der User wird gelöscht: nach dem Commit wie eine neue Generation (Cache, Klartext, Event-Streams). Ohne
    /// <see cref="IGenerationRaisedStep"/>: Sessions räumt der Löschschritt ab und meldet sie über den Kontext (N-3).
    /// </summary>
    public AuthChange UserDeleted(SnugshelfDbContext db, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return new(this, userId, null, GenerationRaised: true, db.SessionEndings);
    }

    /// <summary>
    /// Locks out one device (logout, refresh token reuse detection, device management revoke and API key deletion of
    /// D138): <c>AccessRevokedAt</c> = now, all its refresh tokens revoked, module consequences scoped to this device.
    /// Does not save yet.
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
        await RunStepsAsync(db, RevocationScope.Device(device.UserId, device.Id), _steps, cancellationToken).ConfigureAwait(false);
        return new AuthChange(this, device.UserId, device.Id, GenerationRaised: false, db.SessionEndings);
    }

    /// <summary>Erhöht die Generation in einer eigenen Transaktion. <c>false</c>, wenn es den User nicht gibt.</summary>
    public async Task<bool> RaiseGenerationAsync(Guid userId, SecurityAuditEntry audit, CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.FindAsync([userId], cancellationToken).ConfigureAwait(false);
        if (user is null)
            return false;
        var change = await RaiseGenerationAsync(db, user, audit, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        change.Committed();
        return true;
    }

    /// <summary>
    /// Massen-Änderung (D33 <c>revokeLogins</c>): erhöht die Generation aller User per <c>ExecuteUpdate</c> und ruft die
    /// Schritte mit <see cref="RevocationScope.Everyone"/>. Das schreibt sofort, der Aufrufer hält deshalb eine
    /// Transaktion offen, in der auch das Audit landet. Nach dem Commit <see cref="AllUsersChange.Committed"/>: leert den
    /// ganzen Cache (§7), schließt alle Event-Streams und meldet die Sessions ans Register.
    /// <paramref name="runSteps"/> = <c>false</c> nur im Restore-Nachlauf, der Sessions mit eigenem Schritt schließt (M-2).
    /// </summary>
    public async Task<AllUsersChange> RaiseAllGenerationsAsync(SnugshelfDbContext db, bool runSteps, CancellationToken cancellationToken)
    {
        var count = await RaiseAllGenerationsInDatabaseAsync(db, runSteps ? _steps : [], cancellationToken).ConfigureAwait(false);
        return new AllUsersChange(this, count, db.SessionEndings);
    }

    /// <inheritdoc cref="RaiseAllGenerationsAsync(SnugshelfDbContext, bool, CancellationToken)"/>
    public Task<AllUsersChange> RaiseAllGenerationsAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        RaiseAllGenerationsAsync(db, runSteps: true, cancellationToken);

    /// <summary>
    /// Nur der DB-Teil von <see cref="RaiseAllGenerationsAsync(SnugshelfDbContext, bool, CancellationToken)"/> samt
    /// Schritten, für das CLI <c>keys rotate --now</c> bei gestopptem Server (kein Cache im Speicher, D45). <c>Version</c>
    /// steigt mit, wie beim Speichern über den Kontext.
    /// </summary>
    public static async Task<int> RaiseAllGenerationsInDatabaseAsync(SnugshelfDbContext db, IEnumerable<IGenerationRaisedStep> steps,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(steps);
        var count = await db.Users.ExecuteUpdateAsync(s => s
            .SetProperty(u => u.TokenGeneration, u => u.TokenGeneration + 1)
            .SetProperty(u => u.Version, u => u.Version + 1), cancellationToken).ConfigureAwait(false);
        await RunStepsAsync(db, RevocationScope.Everyone, Ordered(steps), cancellationToken).ConfigureAwait(false);
        return count;
    }

    internal void ApplyAll(ISessionEndings endings)
    {
        reuse.Clear();
        cache.Clear();
        visibility.InvalidateAll();
        events.CloseAll();
        sessions.ApplyEnded(endings.Drain());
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
        sessions.ApplyEnded(change.Endings.Drain());
    }

    private static async Task RunStepsAsync(SnugshelfDbContext db, RevocationScope scope, IReadOnlyList<IGenerationRaisedStep> steps,
        CancellationToken cancellationToken)
    {
        foreach (var step in steps)
            await step.ApplyAsync(db, scope, cancellationToken).ConfigureAwait(false);
    }

    private static List<IGenerationRaisedStep> Ordered(IEnumerable<IGenerationRaisedStep> steps) =>
        [.. steps.OrderBy(s => s.Name, StringComparer.Ordinal)];
}

/// <summary>Eine vorgemerkte Änderung. <see cref="Committed"/> genau nach dem erfolgreichen Speichern aufrufen.</summary>
public sealed record AuthChange(AuthRevocation Owner, Guid UserId, Guid? DeviceId, bool GenerationRaised, ISessionEndings Endings)
{
    public void Committed() => Owner.Apply(this);
}

/// <summary>Vorgemerkte Massen-Änderung, <see cref="Committed"/> genau nach dem Commit aufrufen.</summary>
public sealed record AllUsersChange(AuthRevocation Owner, int Users, ISessionEndings Endings)
{
    public void Committed() => Owner.ApplyAll(Endings);
}
