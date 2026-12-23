using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>Ergebnis des Einlösens: bei Erfolg die User-ID, sonst Status und Code (429 mit Wartezeit).</summary>
/// <summary><c>POST /auth/invite/preview</c>: only what the redeem form prefills (D155 (o)).</summary>
public sealed record InvitePreview(string? PresetName, bool HasAvatar);

public sealed record CodeResult(Guid? UserId, int Status = StatusCodes.Status200OK, string? Code = null, string? Title = null, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;

    public static CodeResult Fail(int status, string code, string title) => new(null, status, code, title);

    public static CodeResult Fail(int status, string code, string title, ProblemText text) => new(null, status, code, title, Text: text);

    public static CodeResult Throttled(TimeSpan wait) =>
        new(null, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, ThrottledProblem.Title, wait, ThrottledProblem.Text(wait));

    public static CodeResult Invalid() => Fail(StatusCodes.Status400BadRequest, ProblemCodes.CodeInvalid, "The code is unknown, expired or already used.");
}

/// <summary>
/// <c>POST /auth/reset</c> und <c>POST /auth/invite</c> (ARCHITECTURE §7, D42): Code im Body, progressive Verzögerung
/// je IP (<see cref="FailedAttemptKeys.Address"/>), vor der Prüfung gefragt. Unbekannt, abgelaufen und eingelöst sind
/// derselbe Fehler. Ein Code gilt einmal: zwei gleichzeitige Einlösungen scheitern an der Version der Zeile.
/// </summary>
public sealed partial class AccountCodeService(
    IServiceProvider services,
    IPasswordHasher hasher,
    AuthRevocation revocation,
    IFailedAttemptThrottle throttle,
    IJobLock locks,
    IAvatarStore avatars,
    TimeProvider time)
{
    /// <summary>
    /// Preview of an open invitation for the redeem form: preset name and whether a preset picture waits. Same throttle as
    /// redeeming; unknown, expired and used are one error. A valid preview does not reset the failure counter.
    /// </summary>
    public async Task<(InvitePreview? Preview, CodeResult? Error)> PreviewInviteAsync(string? code, IPAddress? address, CancellationToken cancellationToken)
    {
        var key = FailedAttemptKeys.Address(address);
        if (throttle.RetryAfter(key) is { } wait)
            return (null, CodeResult.Throttled(wait));
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var hash = AccessCodes.HashInput(code);
        var invitation = hash is null ? null : await db.Invitations.AsNoTracking().SingleOrDefaultAsync(i => i.CodeHash == hash, cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.UsedAt is not null || invitation.ExpiresAt <= time.GetUtcNow())
        {
            throttle.RecordFailure(key);
            return (null, CodeResult.Invalid());
        }
        return (new InvitePreview(invitation.PresetName, avatars.Resolve(invitation.PresetAvatarFile) is not null), null);
    }

    /// <summary>Neues Passwort per Reset-Code. Die Generation steigt, alle Anmeldungen enden. Gesperrte bleiben gesperrt.</summary>
    public async Task<CodeResult> RedeemResetAsync(string? code, string? password, IPAddress? address, CancellationToken cancellationToken)
    {
        var key = FailedAttemptKeys.Address(address);
        if (throttle.RetryAfter(key) is { } wait)
            return CodeResult.Throttled(wait);
        if (AccountRules.CheckPassword(password) is { } passwordError)
            return CodeResult.Fail(StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText, AccountRules.PasswordRule);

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
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var change = await revocation.RaiseGenerationAsync(db, user, new SecurityAuditEntry(SecurityAuditKind.ResetRedeemed,
            new JsonObject { ["codeId"] = row.Id.ToString() }, user.Id, Ip: address?.ToString()), cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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
            return CodeResult.Fail(StatusCodes.Status400BadRequest, nameError, AccountRules.NameRuleText, AccountRules.NameRule);
        if (AccountRules.CheckPassword(password) is { } passwordError)
            return CodeResult.Fail(StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText, AccountRules.PasswordRule);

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

        var user = new User
        {
            Name = userName!.Trim(),
            NameKey = nameKey,
            PasswordHash = hasher.Hash(password!),
            Role = invitation.Role,
            IsGuest = invitation.IsGuest,
            CanRequest = !invitation.IsGuest,
            MaxAge = invitation.MaxAge,
            MaxKeepMarks = invitation.IsGuest ? UserDefaults.GuestMaxKeepMarks : null,
            CreatedAt = now,
        };
        db.Users.Add(user);
        await GrantInvitedLibrariesAsync(db, invitation, user.Id, cancellationToken).ConfigureAwait(false);
        await MapImportAccountAsync(db, invitation, user.Id, cancellationToken).ConfigureAwait(false);
        var presetAvatar = invitation.PresetAvatarFile;
        if (presetAvatar is not null)
            user.AvatarFile = await avatars.CopyAsync(presetAvatar, new AvatarTarget(AvatarTargetKind.User, user.Id), cancellationToken).ConfigureAwait(false);
        invitation.PresetAvatarFile = null;
        invitation.UsedAt = now;
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.InviteRedeemed,
            new JsonObject { ["invitationId"] = invitation.Id.ToString() }, user.Id, Ip: address?.ToString()), now);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            avatars.Delete(user.AvatarFile);
            return CodeResult.Invalid();
        }
        catch
        {
            avatars.Delete(user.AvatarFile);
            throw;
        }
        avatars.Delete(presetAvatar);
        return new CodeResult(user.Id, StatusCodes.Status201Created);
    }

    /// <summary>Bibliotheken der Einladung (M1). Eine inzwischen gelöschte oder gerade gelöschte übergeht die Annahme mit Log-Eintrag (DATA_MODEL).</summary>
    private async Task GrantInvitedLibrariesAsync(SnugshelfDbContext db, Invitation invitation, Guid userId, CancellationToken cancellationToken)
    {
        var wanted = (System.Text.Json.JsonSerializer.Deserialize<List<string>>(invitation.LibraryIds) ?? [])
            .Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToList();
        if (wanted.Count == 0)
            return;
        var existing = await db.Libraries.Where(l => wanted.Contains(l.Id) && l.DeletingAt == null).Select(l => l.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var id in existing)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = userId, LibraryId = id });
        var skipped = wanted.Count - existing.Count;
        if (skipped > 0)
            LogLibrariesSkipped(services.GetRequiredService<ILogger<AccountCodeService>>(), invitation.Id, skipped);
    }

    /// <summary>
    /// The import account of an invitation from "invite as new user" (D155 (o)): mapped to the new user only while it is
    /// still unmapped (an admin may have mapped it by hand meanwhile); an archived or deleted source changes nothing.
    /// </summary>
    private static async Task MapImportAccountAsync(SnugshelfDbContext db, Invitation invitation, Guid userId, CancellationToken cancellationToken)
    {
        if (invitation.ImportSourceId is not { } sourceId || invitation.SourceAccountKey is not { } accountKey)
            return;
        if (!await db.ImportSources.AnyAsync(s => s.Id == sourceId && s.ArchivedAt == null, cancellationToken).ConfigureAwait(false))
            return;
        var map = await db.ImportAccountMaps.SingleOrDefaultAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == accountKey, cancellationToken).ConfigureAwait(false);
        if (map is null)
            db.ImportAccountMaps.Add(new ImportAccountMap { ImportSourceId = sourceId, SourceAccountKey = accountKey, UserId = userId });
        else if (map.UserId is null)
            map.UserId = userId;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Invitation {InvitationId}: {Count} libraries no longer exist and were skipped")]
    private static partial void LogLibrariesSkipped(ILogger logger, Guid invitationId, int count);

    private Task<SnugshelfDbContext> CreateContextAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);
}
