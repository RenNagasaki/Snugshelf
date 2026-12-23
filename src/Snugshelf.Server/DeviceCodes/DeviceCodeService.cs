using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Devices;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.DeviceCodes;

/// <summary>Error of a device code call: status, problem code and, for 429, the wait.</summary>
public sealed record DeviceCodeError(int Status, string Code, string Title, TimeSpan? RetryAfter = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;
}

/// <summary>Value of a successful device code call or its error.</summary>
public sealed record DeviceCodeResult<T>(T? Value, DeviceCodeError? Error)
{
    public static implicit operator DeviceCodeResult<T>(DeviceCodeError error) => new(default, error);
}

/// <summary>
/// Device code login (D138 decision 7, modeled on RFC 8628). The device starts and polls anonymously; a signed-in
/// person looks up, approves or denies the user code. Both codes are stored only as SHA-256. Approve, deny and
/// redemption are conditional on <see cref="DeviceCode.Version"/>; a poll moves <see cref="DeviceCode.LastPolledAt"/>
/// without touching the version, so polling never makes an approval fail.
/// </summary>
public sealed partial class DeviceCodeService(
    IServiceProvider services,
    AuthService auth,
    IUserAuthStateCache cache,
    IFailedAttemptThrottle throttle,
    DeviceCodeLimits limits,
    TimeProvider time) : IDisposable
{
    private const int MaxRedeemAttempts = 3;
    private const int MaxUserCodeAttempts = 10;
    private const int MaxDeviceCodeInputLength = 200;

    /// <summary>The JSON body path of the user code (<see cref="UserCodeRequest"/>, field <c>userCode</c> of the <c>link</c> form).</summary>
    public const string UserCodeField = "userCode";

    // Starts run one at a time (one instance, D26): the caps and the user code uniqueness are exact.
    private readonly SemaphoreSlim _starts = new(1, 1);

    public async Task<DeviceCodeResult<DeviceCodeStarted>> StartAsync(DeviceCodeStartRequest request, IPAddress? address,
        string verificationUri, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(verificationUri);
        var name = Clip(request.DeviceName, Device.MaxNameLength);
        if (name is null)
            return BadRequest("deviceName is required.", ProblemText.Of("problems.request.invalid.auth_device_name_required"));
        if (DisplayText.HasHiddenCharacters(name))
            return BadRequest("deviceName must not contain control or format characters.",
                ProblemText.Of("problems.request.invalid.auth_device_name_hidden_characters"));
        var appVersion = Clip(request.AppVersion, Device.MaxAppVersionLength);
        if (appVersion is not null && DisplayText.HasHiddenCharacters(appVersion))
            return BadRequest("appVersion must not contain control or format characters.",
                ProblemText.Of("problems.request.invalid.auth_app_version_hidden_characters"));
        // "$" of the pattern also matches before a final newline.
        if (request.Platform is not { } platform || !PlatformRegex().IsMatch(platform) || platform.EndsWith('\n')
            || platform is DevicePlatforms.ApiKey or DevicePlatforms.Web)
            return BadRequest("platform must be lowercase [a-z0-9-] of 1 to 40 characters and not api-key or web.",
                ProblemText.Of("problems.request.invalid.auth_platform_invalid"));

        var partition = NetworkPolicy.PartitionKey(address);
        await _starts.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
            var now = Now();
            var open = Open(db, now);
            if (await CapReachedAsync(open.Where(c => c.RequestPartition == partition), limits.MaxOpenPerPartition, now, cancellationToken)
                    .ConfigureAwait(false) is { } partitionWait)
                return CapReached(partitionWait);
            if (await CapReachedAsync(open, limits.MaxOpenTotal, now, cancellationToken).ConfigureAwait(false) is { } totalWait)
                return CapReached(totalWait);

            var userCode = await NewUserCodeAsync(open, cancellationToken).ConfigureAwait(false);
            var deviceCode = System.Buffers.Text.Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(DeviceCodeRules.DeviceCodeBytes));
            db.DeviceCodes.Add(new DeviceCode
            {
                DeviceCodeHash = AuthService.HashToken(deviceCode),
                UserCodeHash = UserCodeHash(userCode),
                DeviceName = name,
                Platform = platform,
                AppVersion = appVersion,
                RequestIp = NetworkPolicy.DisplayAddress(address),
                RequestPartition = partition,
                CreatedAt = now,
                ExpiresAt = now + DeviceCodeRules.ExpiresIn,
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new DeviceCodeResult<DeviceCodeStarted>(new DeviceCodeStarted(deviceCode, userCode, verificationUri,
                verificationUri + "?code=" + userCode, (int)DeviceCodeRules.ExpiresIn.TotalSeconds, (int)DeviceCodeRules.Interval.TotalSeconds), null);
        }
        finally
        {
            _starts.Release();
        }
    }

    /// <summary>
    /// The device polls: pending, slow_down, denied, invalid, or the token pair of a new device of the approver, exactly
    /// once. A user conflict (parallel login of the approver) retries with a fresh context.
    /// </summary>
    public async Task<AuthResult> PollAsync(string? deviceCode, IPAddress? address, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(deviceCode) || deviceCode.Length > MaxDeviceCodeInputLength)
            return DeviceCodeInvalid();
        var hash = AuthService.HashToken(deviceCode);
        var now = Now();
        Guid codeId;
        await using (var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = await db.DeviceCodes.AsNoTracking().SingleOrDefaultAsync(c => c.DeviceCodeHash == hash, cancellationToken).ConfigureAwait(false);
            if (row is null || row.RedeemedAt is not null || row.ExpiresAt <= now)
                return DeviceCodeInvalid();
            var earliest = now - DeviceCodeRules.Interval;
            var polled = await db.DeviceCodes
                .Where(c => c.Id == row.Id && (c.LastPolledAt == null || c.LastPolledAt <= earliest))
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.LastPolledAt, now), cancellationToken).ConfigureAwait(false);
            if (polled == 0)
                return AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.DeviceCodeSlowDown,
                    "Polled too early. Wait interval seconds plus 5 more between polls.");
            if (row.DeniedAt is not null)
                return AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.DeviceCodeDenied, "The sign-in was denied.");
            if (row.ApprovedAt is null)
                return AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.DeviceCodePending, "The sign-in is not approved yet.");
            codeId = row.Id;
        }
        return await RedeemAsync(codeId, address, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AuthResult> RedeemAsync(Guid codeId, IPAddress? address, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
            var now = Now();
            var code = await db.DeviceCodes.SingleOrDefaultAsync(c => c.Id == codeId, cancellationToken).ConfigureAwait(false);
            if (code is not { RedeemedAt: null, DeniedAt: null, ApprovedAt: not null, ApprovedBy: { } approverId } || code.ExpiresAt <= now)
                return DeviceCodeInvalid();
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == approverId, cancellationToken).ConfigureAwait(false);
            if (user is null || user.Disabled || user.IsSystem || user.TokenGeneration != code.ApprovedUserGeneration)
                return DeviceCodeInvalid();

            var signedIn = auth.SignInNewDevice(db, user, new DeviceInfo(null, code.DeviceName, code.Platform, code.AppVersion), now);
            code.RedeemedAt = now;
            code.DeviceId = signedIn.Device.Id;
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.Login,
                new JsonObject { ["deviceId"] = signedIn.Device.Id.ToString(), ["deviceCode"] = true }, user.Id, Ip: address?.ToString()), now);
            try
            {
                await AuthService.SaveSignInAsync(db, user, now, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException e) when (e.Entries.Any(entry => entry.Entity is DeviceCode))
            {
                // Redeemed (or changed) in parallel: a device code signs in exactly once.
                return DeviceCodeInvalid();
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxRedeemAttempts)
            {
                continue;
            }
            catch (DbUpdateConcurrencyException)
            {
                return AuthResult.SignInConflict();
            }
            cache.Invalidate(user.Id);
            return AuthResult.Ok(auth.IssueTokens(user, signedIn));
        }
    }

    /// <summary>What the device says about itself, for the person who is about to approve it. Never clears the throttle.</summary>
    public async Task<DeviceCodeResult<DeviceCodeLookup>> LookupAsync(Guid userId, string? userCode, IPAddress? address, CancellationToken cancellationToken)
    {
        if (Throttled(userId, address) is { } throttled)
            return throttled;
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var code = await FindPendingAsync(db, userCode, cancellationToken).ConfigureAwait(false);
        if (code is null)
            return await WrongUserCodeAsync(userId, address, cancellationToken).ConfigureAwait(false);
        return new DeviceCodeResult<DeviceCodeLookup>(
            new DeviceCodeLookup(code.DeviceName, code.Platform, code.AppVersion, code.RequestIp, code.CreatedAt, code.ExpiresAt), null);
    }

    /// <summary>Approves a pending code for <paramref name="userId"/> with the user's current generation.</summary>
    public Task<DeviceCodeError?> ApproveAsync(Guid userId, string? userCode, IPAddress? address, CancellationToken cancellationToken) =>
        DecideAsync(userId, userCode, address, approve: true, cancellationToken);

    public Task<DeviceCodeError?> DenyAsync(Guid userId, string? userCode, IPAddress? address, CancellationToken cancellationToken) =>
        DecideAsync(userId, userCode, address, approve: false, cancellationToken);

    private async Task<DeviceCodeError?> DecideAsync(Guid userId, string? userCode, IPAddress? address, bool approve, CancellationToken cancellationToken)
    {
        if (Throttled(userId, address) is { } throttled)
            return throttled;
        await using var db = await CreateContextAsync(cancellationToken).ConfigureAwait(false);
        var code = await FindPendingAsync(db, userCode, cancellationToken).ConfigureAwait(false);
        if (code is null)
            return await WrongUserCodeAsync(userId, address, cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null || user.Disabled || user.IsSystem)
            return new DeviceCodeError(StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");

        var now = Now();
        if (approve)
        {
            code.ApprovedBy = userId;
            code.ApprovedAt = now;
            code.ApprovedUserGeneration = user.TokenGeneration;
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.DeviceCodeApproved,
                new JsonObject { ["deviceName"] = code.DeviceName, ["ip"] = code.RequestIp }, userId, userId, address?.ToString()), now);
        }
        else
        {
            code.DeniedAt = now;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Approved or denied in parallel: approved and denied are final.
            return CodeInvalid();
        }
        throttle.RecordSuccess(FailedAttemptKeys.DeviceCode(userId, address));
        return null;
    }

    /// <summary>The open, not yet approved code with this user code, tracked.</summary>
    private Task<DeviceCode?> FindPendingAsync(SnugshelfDbContext db, string? userCode, CancellationToken cancellationToken)
    {
        var hash = AccessCodes.HashInput(userCode, DeviceCodeRules.UserCodeLength);
        if (hash is null)
            return Task.FromResult<DeviceCode?>(null);
        var now = Now();
        return Open(db, now).Where(c => c.UserCodeHash == hash && c.ApprovedAt == null).SingleOrDefaultAsync(cancellationToken);
    }

    private DeviceCodeError? Throttled(Guid userId, IPAddress? address)
    {
        var user = throttle.RetryAfter(FailedAttemptKeys.DeviceCode(userId, address));
        var any = throttle.RetryAfter(FailedAttemptKeys.DeviceCodeAddress(address));
        return user is null && any is null ? null : Throttled(Max(user ?? TimeSpan.Zero, any ?? TimeSpan.Zero));
    }

    private async Task<DeviceCodeError> WrongUserCodeAsync(Guid userId, IPAddress? address, CancellationToken cancellationToken)
    {
        throttle.RecordFailure(FailedAttemptKeys.DeviceCode(userId, address));
        throttle.RecordFailure(FailedAttemptKeys.DeviceCodeAddress(address));
        await services.GetRequiredService<SecurityAuditService>()
            .RecordLoginFailedAsync(userId, null, address?.ToString(), "user_code", cancellationToken).ConfigureAwait(false);
        return CodeInvalid();
    }

    /// <summary>Not expired, not redeemed, not denied.</summary>
    private static IQueryable<DeviceCode> Open(SnugshelfDbContext db, DateTimeOffset now) =>
        db.DeviceCodes.Where(c => c.ExpiresAt > now && c.RedeemedAt == null && c.DeniedAt == null);

    /// <summary>Wait until the oldest of <paramref name="open"/> expires when it already holds <paramref name="max"/> codes.</summary>
    private static async Task<TimeSpan?> CapReachedAsync(IQueryable<DeviceCode> open, int max, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await open.CountAsync(cancellationToken).ConfigureAwait(false) < max)
            return null;
        var first = await open.MinAsync(c => c.ExpiresAt, cancellationToken).ConfigureAwait(false);
        return Max(first - now, TimeSpan.FromSeconds(1));
    }

    private static async Task<string> NewUserCodeAsync(IQueryable<DeviceCode> open, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxUserCodeAttempts; attempt++)
        {
            var userCode = AccessCodes.Generate(DeviceCodeRules.UserCodeLength);
            var hash = UserCodeHash(userCode);
            if (!await open.AnyAsync(c => c.UserCodeHash == hash, cancellationToken).ConfigureAwait(false))
                return userCode;
        }
        throw new InvalidOperationException("No free user code found.");
    }

    private static string UserCodeHash(string userCode) => AccessCodes.HashInput(userCode, DeviceCodeRules.UserCodeLength)!;

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private static string? Clip(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > max ? trimmed[..max] : trimmed;
    }

    private static DeviceCodeError BadRequest(string title, ProblemText text) => new(StatusCodes.Status400BadRequest, ProblemCodes.BadRequest, title, Text: text);

    private static DeviceCodeError Throttled(TimeSpan wait) =>
        new(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, "Too many attempts. Try again later.", wait, ThrottledProblem.Text(wait));

    private static DeviceCodeError CapReached(TimeSpan wait) =>
        new(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, "Too many attempts. Try again later.", wait,
            ProblemText.Of("problems.auth.too_many_attempts.device_codes_open", ("seconds", ApiProblem.RetryAfterSeconds(wait))));

    /// <summary>The user code of <c>lookup</c>, <c>approve</c> and <c>deny</c> is wrong: the form shows it at its field <c>userCode</c>.</summary>
    private static DeviceCodeError CodeInvalid()
    {
        var text = ProblemText.Of("problems.auth.code_invalid.user_code");
        return new(StatusCodes.Status400BadRequest, ProblemCodes.CodeInvalid, "The code is unknown, expired or already used.", Text: text,
            Fields: [new ProblemField(UserCodeField, text)]);
    }

    private static AuthResult DeviceCodeInvalid() =>
        AuthResult.Fail(StatusCodes.Status400BadRequest, ProblemCodes.DeviceCodeInvalid, "The device code is unknown, expired or no longer valid.");

    private Task<SnugshelfDbContext> CreateContextAsync(CancellationToken cancellationToken) =>
        services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(cancellationToken);

    public void Dispose() => _starts.Dispose();

    [GeneratedRegex(DeviceCodeRules.PlatformPattern, RegexOptions.CultureInvariant)]
    private static partial Regex PlatformRegex();
}
