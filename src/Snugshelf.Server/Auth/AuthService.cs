using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Auth;

/// <summary>Token-Paar für ein Device (Antwort von Login, Refresh und Setup-Login).</summary>
public sealed record AuthTokens(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    Guid UserId,
    Guid DeviceId,
    string Role);

/// <summary>Ergebnis eines Auth-Vorgangs: Tokens oder ein Fehler mit Status und Code.</summary>
public sealed record AuthResult(AuthTokens? Tokens, int Status = StatusCodes.Status200OK, string? Code = null, string? Title = null, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;

    public static AuthResult Ok(AuthTokens tokens) => new(tokens);

    public static AuthResult Fail(int status, string code, string title) => new(null, status, code, title);

    public static AuthResult Fail(int status, string code, string title, ProblemText text) => new(null, status, code, title, Text: text);

    public static AuthResult Throttled(TimeSpan wait) =>
        new(null, StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, ThrottledProblem.Title, wait, ThrottledProblem.Text(wait));

    /// <summary>A sign-in that kept losing to concurrent changes of the user (D157 (9)): 503 with <c>Retry-After: 1</c>.</summary>
    public static AuthResult SignInConflict() => new(null, StatusCodes.Status503ServiceUnavailable, ProblemCodes.Unavailable,
        "The sign-in collided with a concurrent change of the account. Try again.", TimeSpan.FromSeconds(1),
        ProblemText.Of("problems.server.unavailable.auth_sign_in_conflict"));
}

/// <summary>Angaben des Clients zum Device beim Login (D56).</summary>
public sealed record DeviceInfo(Guid? DeviceId, string? Name, string? Platform, string? AppVersion);

/// <summary>
/// A device signed in by <see cref="AuthService.SignInNewDevice"/>: the new device and the refresh token plaintext,
/// valid once the caller has committed. <see cref="AuthService.IssueTokens"/> turns it into the token pair.
/// </summary>
public sealed record SignedInDevice(Device Device, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);

/// <summary>
/// Login, Refresh, Logout und Logout-all (ARCHITECTURE §7, D29, D45, D56). Refresh-Tokens sind 256 Bit Zufall,
/// gespeichert wird nur SHA-256. Refreshes derselben Familie laufen nacheinander (eine Instanz, D26).
/// </summary>
public sealed partial class AuthService(
    IServiceProvider services,
    SnugshelfSettings settings,
    IPasswordHasher hasher,
    AccessTokenService accessTokens,
    AuthRevocation revocation,
    RefreshReuseCache reuse,
    IUserAuthStateCache cache,
    IFailedAttemptThrottle throttle,
    TimeProvider time,
    ILogger<AuthService> logger) : IDisposable
{
    public const string ClockJumpNoticeCode = "auth.clock_jump";
    public const string RefreshReuseNoticeCode = "auth.refresh_reuse";

    private const int FamilyStripes = 64;
    private const int MaxLoginAttempts = 3;
    private readonly SemaphoreSlim[] _familyLocks = Enumerable.Range(0, FamilyStripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private TimeSpan ReuseInterval => TimeSpan.FromSeconds(settings.Auth.RefreshReuseSeconds);

    private TimeSpan RefreshLifetime => TimeSpan.FromDays(settings.Auth.RefreshDays);

    public async Task<AuthResult> LoginAsync(string? userName, string? password, DeviceInfo device, IPAddress? address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password) || password.Length > AccountRules.MaxPasswordLength)
            return AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "User name and password are required.",
                ProblemText.Of("problems.request.invalid.auth_sign_in_required"));

        var throttleKey = FailedAttemptKeys.UserAndAddress(userName, address);
        if (throttle.RetryAfter(throttleKey) is { } wait)
            return AuthResult.Throttled(wait);

        var ip = address?.ToString();
        var audit = services.GetRequiredService<SecurityAuditService>();
        var nameKey = User.NormalizeName(userName);
        string? verifiedHash = null;
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
            var user = await db.Users.SingleOrDefaultAsync(u => u.NameKey == nameKey, cancellationToken).ConfigureAwait(false);
            // Ein neuer Versuch prüft das Passwort nur erneut, wenn sich der Hash inzwischen geändert hat.
            var passwordOk = user is { IsSystem: false } && verifiedHash is not null && user.PasswordHash == verifiedHash
                || hasher.Verify(password, user is { IsSystem: false } ? user.PasswordHash : null);
            if (user is null || !passwordOk)
            {
                throttle.RecordFailure(throttleKey);
                await audit.RecordLoginFailedAsync(user?.Id, user is null ? userName : null, ip, "credentials", cancellationToken).ConfigureAwait(false);
                return AuthResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.InvalidCredentials, "Wrong user name or password.");
            }
            verifiedHash = user.PasswordHash;
            throttle.RecordSuccess(throttleKey);
            if (user.Disabled)
            {
                await audit.RecordLoginFailedAsync(user.Id, null, ip, "disabled", cancellationToken).ConfigureAwait(false);
                return AuthResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.UserDisabled, "This account is disabled.");
            }

            var now = time.GetUtcNow();
            if (hasher.NeedsRehash(user.PasswordHash))
                user.PasswordHash = hasher.Hash(password);
            var (adopted, clockJump) = await AdoptDeviceAsync(db, user, device, now, cancellationToken).ConfigureAwait(false);
            var signedIn = adopted is null ? SignInNewDevice(db, user, device, now) : SignIn(db, user, adopted, now);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.Login, new JsonObject { ["deviceId"] = signedIn.Device.Id.ToString() }, user.Id, Ip: ip), now);
            try
            {
                await SaveSignInAsync(db, user, now, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxLoginAttempts)
            {
                // A rehash, a re-adoption of the same device, a new generation or a disable of the user came in between.
                continue;
            }
            catch (DbUpdateConcurrencyException)
            {
                LogSignInConflict(logger, user.Id, MaxLoginAttempts);
                return AuthResult.SignInConflict();
            }
            // Neues Device: Der Cache-Eintrag des Users kennt es noch nicht.
            cache.Invalidate(user.Id);
            return await LoggedInAsync(user, signedIn, clockJump, now, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<AuthResult> LoggedInAsync(User user, SignedInDevice signedIn, DateTimeOffset? clockJump, DateTimeOffset now,
        CancellationToken cancellationToken)
    {

        if (clockJump is { } revokedAt)
        {
            LogClockJump(logger, revokedAt, now);
            await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, ClockJumpNoticeCode, string.Empty,
                $"A device was revoked at {revokedAt:O}, which is after the current server time {now:O}. The server clock jumped back.",
                cancellationToken).ConfigureAwait(false);
        }
        return AuthResult.Ok(IssueTokens(user, signedIn));
    }

    /// <summary>
    /// Signs in a NEW device of <paramref name="user"/> inside the caller's context and transaction (login, device code
    /// redemption, D138): adds the device (platform <c>api-key</c> stored as <c>unknown</c>) and a new refresh token
    /// family with the user's current generation; the user entity stays unchanged. It neither saves nor audits: the caller
    /// writes its audit, saves through <see cref="SaveSignInAsync"/>, then calls <see cref="IUserAuthStateCache.Invalidate"/>
    /// for the user (the cache entry does not know the device yet) and <see cref="IssueTokens"/>.
    /// </summary>
    public SignedInDevice SignInNewDevice(SnugshelfDbContext db, User user, DeviceInfo info, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(info);
        var device = new Device
        {
            UserId = user.Id,
            Name = Clip(info.Name, Device.MaxNameLength) ?? "Unknown device",
            Platform = LoginPlatform(info.Platform) ?? UnknownPlatform,
            AppVersion = Clip(info.AppVersion, Device.MaxAppVersionLength),
            CreatedAt = now,
            LastSeenAt = now,
        };
        db.Devices.Add(device);
        return SignIn(db, user, device, now);
    }

    /// <summary>Token pair of a device signed in by <see cref="SignInNewDevice"/>, after the caller's commit.</summary>
    public AuthTokens IssueTokens(User user, SignedInDevice signedIn)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(signedIn);
        return Tokens(user, signedIn.Device.Id, signedIn.RefreshToken, signedIn.RefreshTokenExpiresAt);
    }

    private SignedInDevice SignIn(SnugshelfDbContext db, User user, Device device, DateTimeOffset now)
    {
        var (refreshToken, refreshRow) = NewRefreshToken(device.Id, Guid.CreateVersion7(), user.TokenGeneration, now);
        db.RefreshTokens.Add(refreshRow);
        return new SignedInDevice(device, refreshToken, refreshRow.ExpiresAt);
    }

    /// <summary>
    /// Saves a sign-in (D157 (9)): the tracked changes and <c>LastLoginAt</c>/<c>LastActivityAt</c> of the user in one
    /// transaction. The two times go through <c>ExecuteUpdate</c> without <c>Version</c> and only move forward, so
    /// concurrent sign-ins of one user never conflict on the user row. A <see cref="DbUpdateConcurrencyException"/>
    /// still comes from a tracked versioned row (rehash, re-adopted device, device code) that changed meanwhile, or
    /// when the user was disabled or got a new generation since it was read (the new tokens would be dead at once).
    /// </summary>
    public static async Task SaveSignInAsync(SnugshelfDbContext db, User user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(user);
        var (userId, generation) = (user.Id, user.TokenGeneration);
        var at = SnugshelfDbContext.TruncateToMicroseconds(now);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var stamped = await db.Users
            .Where(u => u.Id == userId && u.TokenGeneration == generation && !u.Disabled)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.LastLoginAt, u => u.LastLoginAt == null || u.LastLoginAt < at ? at : u.LastLoginAt)
                .SetProperty(u => u.LastActivityAt, u => u.LastActivityAt == null || u.LastActivityAt < at ? at : u.LastActivityAt),
                cancellationToken).ConfigureAwait(false);
        if (stamped == 0)
            throw new DbUpdateConcurrencyException("The user was disabled or got a new token generation during the sign-in.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<AuthResult> RefreshAsync(string? refreshToken, IPAddress? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(refreshToken) || refreshToken.Length > 200)
            return Revoked();
        var hash = HashToken(refreshToken);
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var familyId = await db.RefreshTokens.Where(t => t.Hash == hash).Select(t => (Guid?)t.FamilyId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (familyId is null)
            return Revoked();

        var familyLock = _familyLocks[(familyId.Value.GetHashCode() & int.MaxValue) % FamilyStripes];
        await familyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Unter dem Lock frisch lesen: Ein paralleler Refresh hat das Token womöglich gerade ersetzt.
            var row = await db.RefreshTokens.SingleAsync(t => t.Hash == hash, cancellationToken).ConfigureAwait(false);
            var device = await db.Devices.FindAsync([row.DeviceId], cancellationToken).ConfigureAwait(false);
            var user = device is null ? null : await db.Users.FindAsync([device.UserId], cancellationToken).ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (device is null || user is null || user.Disabled || user.IsSystem
                || row.UserTokenGeneration != user.TokenGeneration || row.RevokedAt is not null || row.ExpiresAt <= now)
                return Revoked();

            if (row.ReplacedById is null)
            {
                var (successorToken, successor) = NewRefreshToken(device.Id, row.FamilyId, user.TokenGeneration, now);
                db.RefreshTokens.Add(successor);
                row.ReplacedAt = now;
                row.ReplacedById = successor.Id;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                reuse.Put(row.Id, new RefreshReuseCache.Entry(successor.Id, successorToken, successor.ExpiresAt, row.FamilyId, device.Id, user.Id, now + ReuseInterval));
                return AuthResult.Ok(Tokens(user, device.Id, successorToken, successor.ExpiresAt));
            }

            // Schon ersetzt: das unmittelbar ersetzte Token im Reuse-Intervall (D29)?
            var next = await db.RefreshTokens.FindAsync([row.ReplacedById.Value], cancellationToken).ConfigureAwait(false);
            if (row.ReplacedAt is { } replacedAt && now - replacedAt <= ReuseInterval
                && next is { ReplacedById: null, RevokedAt: null })
            {
                return reuse.Find(row.Id) is { } entry && entry.SuccessorId == next.Id
                    ? AuthResult.Ok(Tokens(user, device.Id, entry.Plaintext, entry.SuccessorExpiresAt))
                    : AuthResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.RefreshRetryUnavailable,
                        "The refresh was already answered and its result is no longer available. Sign in again.");
            }

            // Reuse-Erkennung: älteres Token der Familie oder Wiederholung nach dem Intervall.
            var family = await db.RefreshTokens.Where(t => t.FamilyId == row.FamilyId && t.RevokedAt == null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var token in family)
                token.RevokedAt = now;
            // Das Device sperren nur über AuthRevocation (D81, B-5): dort enden auch seine Sessions.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var change = await revocation.RevokeDeviceAsync(db, device, cancellationToken).ConfigureAwait(false);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.RefreshReuse,
                new JsonObject { ["deviceId"] = device.Id.ToString(), ["familyId"] = row.FamilyId.ToString() },
                user.Id, Ip: address?.ToString()), now);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            reuse.RemoveFamily(row.FamilyId);
            change.Committed();
            LogRefreshReuse(logger, user.Id, device.Id);
            await services.GetRequiredService<IAdminNotices>().RaiseAsync(AdminNoticeSeverity.Warning, RefreshReuseNoticeCode, device.Id.ToString(),
                $"A replaced refresh token was presented again for device {device.Id} of user {user.Id}. All its sign-ins were revoked.",
                cancellationToken).ConfigureAwait(false);
            return Revoked();
        }
        finally
        {
            familyLock.Release();
        }
    }

    /// <summary>Meldet das aufrufende Device ab (D56). <c>false</c>, wenn es nicht (mehr) zum User gehört.</summary>
    public async Task<bool> LogoutAsync(Guid userId, Guid deviceId, CancellationToken cancellationToken)
    {
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var device = await db.Devices.FindAsync([deviceId], cancellationToken).ConfigureAwait(false);
        if (device is null || device.UserId != userId)
            return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var change = await revocation.RevokeDeviceAsync(db, device, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        change.Committed();
        return true;
    }

    /// <summary>„Abmelden auf allen Geräten“: neue Generation (§7).</summary>
    public Task<bool> LogoutAllAsync(Guid userId, IPAddress? address, CancellationToken cancellationToken) =>
        revocation.RaiseGenerationAsync(userId,
            new SecurityAuditEntry(SecurityAuditKind.LogoutAll, [], userId, userId, address?.ToString()), cancellationToken);

    /// <summary>
    /// <c>PUT /users/me/password</c> (§7): prüft das bisherige Passwort (Drosselung je User und IP), erhöht die
    /// Generation und gibt dem aufrufenden Device ein neues Token-Paar. Alle anderen Devices springen zur Anmeldung.
    /// </summary>
    public async Task<AuthResult> ChangePasswordAsync(Guid userId, Guid deviceId, string? currentPassword, string? newPassword,
        IPAddress? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(currentPassword) || currentPassword.Length > AccountRules.MaxPasswordLength)
            return AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, "The current password is required.",
                ProblemText.Of("problems.request.invalid.auth_current_password_required"));
        if (AccountRules.CheckPassword(newPassword) is { } passwordError)
            return AuthResult.Fail(StatusCodes.Status400BadRequest, passwordError, AccountRules.PasswordRuleText, AccountRules.PasswordRule);

        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.FindAsync([userId], cancellationToken).ConfigureAwait(false);
        var device = await db.Devices.FindAsync([deviceId], cancellationToken).ConfigureAwait(false);
        if (user is null || user.IsSystem || user.Disabled || device is null || device.UserId != userId)
            return AuthResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");

        var check = throttle.VerifyPassword(hasher, user, currentPassword, address);
        if (check.RetryAfter is { } wait)
            return AuthResult.Throttled(wait);
        if (!check.Valid)
            return AuthResult.Fail(StatusCodes.Status403Forbidden, ProblemCodes.InvalidCredentials, "The current password is wrong.",
                ProblemText.Of("problems.auth.invalid_credentials.current_password"));

        var now = time.GetUtcNow();
        user.PasswordHash = hasher.Hash(newPassword!);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Das aufrufende Device bleibt angemeldet und spielt weiter (ARCHITECTURE §10, D81 B-5).
        var change = await revocation.RaiseGenerationAsync(db, user,
            new SecurityAuditEntry(SecurityAuditKind.PasswordChanged, new JsonObject { ["deviceId"] = deviceId.ToString() }, userId, userId, address?.ToString()),
            cancellationToken, exceptDeviceId: deviceId).ConfigureAwait(false);
        // Neue Familie mit der neuen Generation, die alten Tokens gelten mit der alten Generation nicht mehr.
        var (refreshToken, refreshRow) = NewRefreshToken(device.Id, Guid.CreateVersion7(), user.TokenGeneration, now);
        db.RefreshTokens.Add(refreshRow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        change.Committed();
        return AuthResult.Ok(Tokens(user, device.Id, refreshToken, refreshRow.ExpiresAt));
    }

    /// <summary>SHA-256 hex des Klartexts, so steht ein Refresh-Token in der DB.</summary>
    public static string HashToken(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private AuthTokens Tokens(User user, Guid deviceId, string refreshToken, DateTimeOffset refreshExpiresAt)
    {
        var (access, expiresAt) = accessTokens.Issue(user, deviceId);
        return new AuthTokens(access, expiresAt, refreshToken, refreshExpiresAt, user.Id, deviceId, AccessTokenService.RoleName(user.Role));
    }

    private (string Plaintext, RefreshToken Row) NewRefreshToken(Guid deviceId, Guid familyId, long generation, DateTimeOffset now)
    {
        var plaintext = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return (plaintext, new RefreshToken
        {
            DeviceId = deviceId,
            FamilyId = familyId,
            Hash = HashToken(plaintext),
            UserTokenGeneration = generation,
            CreatedAt = now,
            ExpiresAt = now + RefreshLifetime,
        });
    }

    /// <summary>
    /// D56: Die <c>deviceId</c> des Clients gilt nur, wenn das Device dem User gehört und sein <c>AccessRevokedAt</c>
    /// vor jetzt liegt (in Millisekunden, sonst wäre ein neues Token nicht von einem widerrufenen zu unterscheiden).
    /// Sonst ein neues Device. Liegt <c>AccessRevokedAt</c> nach jetzt, ist die Uhr zurückgesprungen. An API key device
    /// is never adopted (D138). <c>null</c> = the caller signs in a new device.
    /// </summary>
    private static async Task<(Device? Device, DateTimeOffset? ClockJump)> AdoptDeviceAsync(
        SnugshelfDbContext db, User user, DeviceInfo info, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset? clockJump = null;
        if (info.DeviceId is { } id && await db.Devices.FindAsync([id], cancellationToken).ConfigureAwait(false) is { } existing
            && existing.UserId == user.Id
            && !await db.ApiKeys.AnyAsync(k => k.DeviceId == id, cancellationToken).ConfigureAwait(false))
        {
            if (existing.AccessRevokedAt is not { } revoked || revoked.ToUnixTimeMilliseconds() < now.ToUnixTimeMilliseconds())
            {
                existing.Name = Clip(info.Name, Device.MaxNameLength) ?? existing.Name;
                existing.Platform = LoginPlatform(info.Platform) ?? existing.Platform;
                existing.AppVersion = Clip(info.AppVersion, Device.MaxAppVersionLength) ?? existing.AppVersion;
                existing.LastSeenAt = now;
                return (existing, null);
            }
            if (revoked > now)
                clockJump = revoked;
        }
        return (null, clockJump);
    }

    private const string UnknownPlatform = Devices.DevicePlatforms.Unknown;

    /// <summary>Client platform of a login; <c>api-key</c> in any case belongs only to API key devices (D138).</summary>
    private static string? LoginPlatform(string? platform)
    {
        var clipped = Clip(platform, Device.MaxPlatformLength);
        return clipped is not null && string.Equals(clipped, Devices.DevicePlatforms.ApiKey, StringComparison.OrdinalIgnoreCase) ? UnknownPlatform : clipped;
    }

    private static string? Clip(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private static AuthResult Revoked() =>
        AuthResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.RefreshRevoked, "The refresh token is no longer valid. Sign in again.");

    private Task<SnugshelfDbContext> CreateContextAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);

    public void Dispose()
    {
        foreach (var semaphore in _familyLocks)
            semaphore.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refresh token reuse for user {UserId}, device {DeviceId}: family revoked")]
    private static partial void LogRefreshReuse(ILogger logger, Guid userId, Guid deviceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in of user {UserId} lost {Attempts} times to concurrent changes: answered 503")]
    private static partial void LogSignInConflict(ILogger logger, Guid userId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Device revoked at {RevokedAt}, after the current time {Now}: clock jumped back, new device created")]
    private static partial void LogClockJump(ILogger logger, DateTimeOffset revokedAt, DateTimeOffset now);
}
