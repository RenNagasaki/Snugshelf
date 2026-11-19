using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Keys;

/// <summary>Antwort von <c>POST /admin/keys/rotate</c>: neue <c>kid</c>s und ob alle Anmeldungen widerrufen wurden.</summary>
public sealed record KeysRotatedView(DateTimeOffset RotatedAt, bool RevokedLogins, string AccessTokenKid, string MediaUrlKid);

/// <summary>Ergebnis der Sofort-Rotation: Wert oder Fehler mit Status, Code und bei Drosselung <see cref="RetryAfter"/>.</summary>
public sealed record KeyRotationOutcome(KeysRotatedView? Value, int Status = StatusCodes.Status200OK, string? Code = null, string? Title = null, TimeSpan? RetryAfter = null)
{
    public static KeyRotationOutcome Fail(int status, string code, string title) => new(null, status, code, title);
}

/// <summary>
/// Sofort-Rotation im Betrieb (D33, ARCHITECTURE §9 „Schlüssel“, M0 T12): prüft das Passwort des Admins (Drosselung je
/// User und IP), verwirft JWT- und HMAC-Schlüssel sofort über <see cref="IKeyRotation"/> (Lock <c>keys</c>, der
/// Pseudonym-Schlüssel bleibt, D37) und erhöht mit <c>revokeLogins</c> die Generation aller User über
/// <see cref="AuthRevocation"/>. Audit <c>KeysRotated</c> mit <c>source=api</c> in derselben Transaktion, danach
/// eine <c>AdminNotice</c>. Die Schlüssel rotieren vor der Transaktion: Scheitert sie, sind die alten Tokens trotzdem
/// ungültig, und ein zweiter Aufruf holt den Widerruf nach.
/// </summary>
public sealed class KeyRotationService(
    IServiceProvider services,
    IKeyRotation keys,
    AuthRevocation revocation,
    IPasswordHasher hasher,
    IFailedAttemptThrottle throttle,
    TimeProvider time)
{
    /// <summary>Code des Hinweises an alle Admins nach jeder Sofort-Rotation (API und CLI).</summary>
    public const string NoticeCode = "keys.rotated";

    public async Task<KeyRotationOutcome> RotateNowAsync(Guid actorId, string? password, bool revokeLogins, IPAddress? address,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(password) || password.Length > AccountRules.MaxPasswordLength)
            return KeyRotationOutcome.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The password is required.");

        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Frisch lesen: Der Handelnde kann gerade gesperrt oder herabgestuft worden sein.
        var actor = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == actorId, cancellationToken).ConfigureAwait(false);
        if (actor is not { Role: UserRole.Admin, Disabled: false, IsSystem: false })
            return KeyRotationOutcome.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The signed-in admin is no longer an active admin.");

        var check = throttle.VerifyPassword(hasher, actor, password, address);
        if (check.RetryAfter is { } wait)
            return new KeyRotationOutcome(null, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, "Too many failed attempts. Try again later.", wait);
        if (!check.Valid)
            return KeyRotationOutcome.Fail(StatusCodes.Status403Forbidden, ProblemCodes.InvalidCredentials, "The password is wrong.");

        var rotated = await keys.RotateAsync(KeyRotationMode.Immediate, cancellationToken).ConfigureAwait(false);

        AllUsersChange? change = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            if (revokeLogins)
                change = await revocation.RaiseAllGenerationsAsync(db, cancellationToken).ConfigureAwait(false);
            SecurityAuditService.Add(db, AuditEntry("api", revokeLogins, rotated, actorId, address?.ToString()), time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        change?.Committed();

        await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, NoticeCode, string.Empty,
            NoticeMessage("an admin", revokeLogins), cancellationToken).ConfigureAwait(false);
        return new KeyRotationOutcome(new KeysRotatedView(rotated.RotatedAt, revokeLogins, rotated.AccessTokenKid, rotated.MediaUrlKid));
    }

    /// <summary>Audit-Eintrag <c>KeysRotated</c> der Sofort-Rotation, gemeinsam für API und CLI (<c>source</c>).</summary>
    public static SecurityAuditEntry AuditEntry(string source, bool revokeLogins, KeyRotationResult rotated, Guid? actorId, string? ip)
    {
        ArgumentNullException.ThrowIfNull(rotated);
        var detail = new JsonObject
        {
            ["source"] = source,
            ["mode"] = "immediate",
            ["revokeLogins"] = revokeLogins,
            ["accessTokenKid"] = rotated.AccessTokenKid,
            ["mediaUrlKid"] = rotated.MediaUrlKid,
        };
        return new SecurityAuditEntry(SecurityAuditKind.KeysRotated, detail, ActorId: actorId, Ip: ip);
    }

    /// <summary>Text der <c>AdminNotice</c> (ohne Namen, D37).</summary>
    public static string NoticeMessage(string by, bool revokeLogins) => revokeLogins
        ? $"The signing keys were rotated immediately by {by}. All sign-ins, image URLs and API keys were revoked."
        : $"The signing keys were rotated immediately by {by}. Access tokens and image URLs were replaced, sign-ins stay valid.";
}
