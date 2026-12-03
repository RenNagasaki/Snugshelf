using System.Globalization;
using System.Net;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Devices;

/// <summary>
/// The key check of D138 decision 3: format, <see cref="ApiKeyCache"/>, the DB on a miss, then the user state
/// (<see cref="IUserAuthStateCache.IsApiKeyValidAsync"/>). Only unknown or malformed keys count as failed attempts.
/// </summary>
public sealed class ApiKeyAuthenticator(
    IServiceProvider services,
    ApiKeyCache cache,
    IUserAuthStateCache users,
    IFailedAttemptThrottle throttle,
    ActivityBuffer activity) : IApiKeyAuthenticator
{
    public const string FailureReason = "api_key";

    public async Task<ApiKeyResult> AuthenticateAsync(string key, IPAddress? client, CancellationToken cancellationToken)
    {
        if (!ApiKeyText.IsWellFormed(key))
            return await UnknownAsync(client, cancellationToken).ConfigureAwait(false);

        var hash = ApiKeyText.Hash(key);
        if (!cache.TryGet(hash, out var entry))
        {
            if (await LoadAsync(hash, cancellationToken).ConfigureAwait(false) is not { } loaded)
                return await UnknownAsync(client, cancellationToken).ConfigureAwait(false);
            cache.Add(hash, loaded);
            entry = loaded;
        }

        if (entry.Deleted || !await users.IsApiKeyValidAsync(entry.UserId, entry.DeviceId, entry.Generation, cancellationToken).ConfigureAwait(false))
            return ApiKeyResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.ApiKeyInvalid);

        activity.Touch(entry.UserId, entry.DeviceId);
        var identity = new ClaimsIdentity(
            [
                new Claim(SnugshelfClaims.Subject, entry.UserId.ToString()),
                new Claim(SnugshelfClaims.Role, SnugshelfClaims.UserRole),
                new Claim(SnugshelfClaims.Device, entry.DeviceId.ToString()),
                new Claim(SnugshelfClaims.Kind, SnugshelfClaims.ApiKeyKind),
                new Claim(SnugshelfClaims.IssuedAtMs, entry.DeviceCreatedAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
            ],
            SnugshelfAuth.Scheme, SnugshelfClaims.Subject, SnugshelfClaims.Role);
        return ApiKeyResult.Success(new ClaimsPrincipal(identity));
    }

    private async Task<ApiKeyResult> UnknownAsync(IPAddress? client, CancellationToken cancellationToken)
    {
        var throttleKey = FailedAttemptKeys.ApiKey(client);
        // The handler runs before the rate limiter: a throttled partition must not cause DB writes.
        if (throttle.RetryAfter(throttleKey) is { } wait)
            return ApiKeyResult.Fail(StatusCodes.Status429TooManyRequests, ProblemCodes.TooManyAttempts, wait);
        throttle.RecordFailure(throttleKey);
        await services.GetRequiredService<SecurityAuditService>()
            .RecordLoginFailedAsync(null, null, client?.ToString(), FailureReason, cancellationToken).ConfigureAwait(false);
        return ApiKeyResult.Fail(StatusCodes.Status401Unauthorized, ProblemCodes.Unauthorized);
    }

    private async Task<ApiKeyCacheEntry?> LoadAsync(string hash, CancellationToken cancellationToken)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await (from k in db.ApiKeys.AsNoTracking()
                      join d in db.Devices on k.DeviceId equals d.Id
                      where k.Hash == hash
                      select new ApiKeyCacheEntry(k.Id, k.UserId, k.DeviceId, d.CreatedAt, k.UserTokenGeneration, k.DeletedAt != null))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
    }
}
