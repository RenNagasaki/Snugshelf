using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>Ergebnis des Einlösens: bei Erfolg die User-ID, sonst Status und Code (429 mit Wartezeit).</summary>
public sealed record CodeResult(Guid? UserId, int Status = StatusCodes.Status200OK, string? Code = null, string? Title = null, TimeSpan? RetryAfter = null)
{
    public static CodeResult Fail(int status, string code, string title) => new(null, status, code, title);

    public static CodeResult Throttled(TimeSpan wait) => new(null, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, "Too many failed attempts. Try again later.", wait);

    public static CodeResult Invalid() => Fail(StatusCodes.Status400BadRequest, ProblemCodes.CodeInvalid, "The code is unknown, expired or already used.");
}

/// <summary>
/// <c>POST /auth/reset</c> und <c>POST /auth/invite</c> (ARCHITECTURE §7, D42): Code im Body, progressive Verzögerung
/// je IP (<see cref="FailedAttemptKeys.Address"/>), vor der Prüfung gefragt. Unbekannt, abgelaufen und eingelöst sind
/// derselbe Fehler. Ein Code gilt einmal: zwei gleichzeitige Einlösungen scheitern an der Version der Zeile.
/// </summary>
public sealed class AccountCodeService(
    IServiceProvider services,
    IPasswordHasher hasher,
    AuthRevocation revocation,
    IFailedAttemptThrottle throttle,
    IJobLock locks,
    TimeProvider time)
{
    /// <summary>Neues Passwort per Reset-Code. Die Generation steigt, alle Anmeldungen enden. Gesperrte bleiben gesperrt.</summary>
    public async Task<CodeResult> RedeemResetAsync(string? code, string? password, IPAddress? address, CancellationToken cancellationToken)
    {
        var key = FailedAttemptKeys.Address(address);
        if (throttle.RetryAfter(key) is { } wait)
            return CodeResult.Throttled(wait);
        if (AccountRules.CheckPassword(password) is { } passwordError)
            return CodeResult.Fail(StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText);

        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var hash = AccessCodes.HashInput(code);
        var row = hash is null ? null : await db.PasswordResetCodes.SingleOrDefaultAsync(c => c.CodeHash == hash, cancellationToken).ConfigureAwait(false);
        var user = row is null ? null : await db.Users.SingleOrDefaultAsync(u => u.Id == row.UserId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.UsedAt is not null || row.ExpiresAt <= now || user is null || user.IsSystem)
        {
            throttle.RecordFailure(key);
            return CodeResult.Invalid();
        }

        row.UsedAt = now;
        user.PasswordHash = hasher.Hash(password!);
        var change = revocation.RaiseGeneration(db, user, new SecurityAuditEntry(SecurityAuditKind.ResetRedeemed,
            new JsonObject { ["codeId"] = row.Id.ToString() }, user.Id, Ip: address?.ToString()));
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Parallel eingelöst: Der Code gilt nur einmal.
            return CodeResult.Invalid();
        }
        change.Committed();
        throttle.RecordSuccess(key);
        return new CodeResult(user.Id);
    }

    /// <summary>Einladung annehmen: legt den User mit den Voreinstellungen der Einladung an.</summary>
    public async Task<CodeResult> RedeemInviteAsync(string? code, string? userName, string? password, IPAddress? address, CancellationToken cancellationToken)
    {
        var key = FailedAttemptKeys.Address(address);
        if (throttle.RetryAfter(key) is { } wait)
            return CodeResult.Throttled(wait);
        if (AccountRules.CheckName(userName) is { } nameError)
            return CodeResult.Fail(StatusCodes.Status400BadRequest, nameError, AccountRules.NameRuleText);
        if (AccountRules.CheckPassword(password) is { } passwordError)
            return CodeResult.Fail(StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText);

        // Eine Einladung als Admin ändert die Admin-Menge (D38).
        await using var adminSet = await locks.AcquireAsync(SetupService.AdminSetLock, cancellationToken).ConfigureAwait(false);
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var hash = AccessCodes.HashInput(code);
        var invitation = hash is null ? null : await db.Invitations.SingleOrDefaultAsync(i => i.CodeHash == hash, cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.UsedAt is not null || invitation.ExpiresAt <= now)
        {
            throttle.RecordFailure(key);
            return CodeResult.Invalid();
        }
        throttle.RecordSuccess(key);

        var nameKey = User.NormalizeName(userName!);
        if (await db.Users.AnyAsync(u => u.NameKey == nameKey, cancellationToken).ConfigureAwait(false))
            return CodeResult.Fail(StatusCodes.Status409Conflict, ProblemCodes.NameTaken, "The user name is taken.");

        // MaxAge und die Bibliotheken übernimmt die Annahme, sobald es die Felder gibt (M1).
        var user = new User
        {
            Name = userName!.Trim(),
            NameKey = nameKey,
            PasswordHash = hasher.Hash(password!),
            Role = invitation.Role,
            IsGuest = invitation.IsGuest,
            CreatedAt = now,
        };
        db.Users.Add(user);
        invitation.UsedAt = now;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.InviteRedeemed,
            new JsonObject { ["invitationId"] = invitation.Id.ToString() }, user.Id, Ip: address?.ToString()), now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CodeResult.Invalid();
        }
        return new CodeResult(user.Id, StatusCodes.Status201Created);
    }

    private Task<SnugshelfDbContext> CreateContextAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);
}
