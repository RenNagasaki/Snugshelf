using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Http;

namespace Snugshelf.Server.Devices;

/// <summary>Result of <see cref="ApiKeyService.CreateAsync"/>: the key or a problem.</summary>
public sealed record ApiKeyCreateResult(ApiKeyCreated? Key, int Status = StatusCodes.Status201Created, string? Code = null, string? Title = null,
    ProblemText? Text = null, IReadOnlyList<ProblemField>? Fields = null) : IProblemOutcome
{
    string? IProblemOutcome.Message => Title;
}

/// <summary>
/// Own API keys (D138 decision 4): create with a device of its own (platform <c>api-key</c>), list, delete. Deleting goes
/// through <see cref="DeviceService.RevokeAsync"/>, like revoking the key device.
/// </summary>
public sealed class ApiKeyService(IDbContextFactory<SnugshelfDbContext> contexts, DeviceService devices, TimeProvider time) : IDisposable
{
    private const int Stripes = 64;
    private readonly SemaphoreSlim[] _userLocks = [.. Enumerable.Range(0, Stripes).Select(_ => new SemaphoreSlim(1, 1))];

    public async Task<ApiKeyCreateResult> CreateAsync(Guid userId, string? name, IPAddress? address, CancellationToken cancellationToken)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > ApiKey.MaxNameLength || DisplayText.HasHiddenCharacters(trimmed))
            return new ApiKeyCreateResult(null, StatusCodes.Status400BadRequest, ProblemCodes.BadRequest,
                $"The name needs 1 to {ApiKey.MaxNameLength} characters without control or format characters.",
                ProblemText.Of("problems.request.invalid.auth_api_key_name", ("max", ApiKey.MaxNameLength)));

        // One instance per DB (D26): a lock per user keeps the limit exact for parallel requests.
        var userLock = _userLocks[(userId.GetHashCode() & int.MaxValue) % Stripes];
        await userLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var user = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem && !u.Disabled)
                .Select(u => new { u.TokenGeneration }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (user is null)
                return new ApiKeyCreateResult(null, StatusCodes.Status401Unauthorized, ProblemCodes.TokenRevoked, "The sign-in is no longer valid.");
            if (await db.ApiKeys.CountAsync(k => k.UserId == userId && k.DeletedAt == null, cancellationToken).ConfigureAwait(false) >= ApiKeyFormat.MaxKeysPerUser)
                return new ApiKeyCreateResult(null, StatusCodes.Status409Conflict, ProblemCodes.ApiKeyLimitReached,
                    $"There are already {ApiKeyFormat.MaxKeysPerUser} API keys. Delete one first.",
                    ProblemText.Of("problems.apikey.limit_reached.max", ("count", ApiKeyFormat.MaxKeysPerUser)));

            var now = time.GetUtcNow();
            var plaintext = ApiKeyText.Generate();
            var device = new Device { UserId = userId, Name = trimmed, Platform = DevicePlatforms.ApiKey, CreatedAt = now, LastSeenAt = now };
            var key = new ApiKey
            {
                UserId = userId, DeviceId = device.Id, Name = trimmed, Hash = ApiKeyText.Hash(plaintext), UserTokenGeneration = user.TokenGeneration,
                CreatedAt = now,
            };
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            db.Devices.Add(device);
            db.ApiKeys.Add(key);
            SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.ApiKeyCreated,
                new JsonObject { ["deviceId"] = device.Id.ToString(), ["name"] = trimmed }, userId, userId, address?.ToString()), now);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ApiKeyCreateResult(new ApiKeyCreated(key.Id, key.Name, device.Id, key.CreatedAt, plaintext));
        }
        finally
        {
            userLock.Release();
        }
    }

    /// <summary>The not deleted keys of the user, oldest first, with their validity.</summary>
    public async Task<IReadOnlyList<ApiKeyView>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.IsSystem }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var rows = await (from k in db.ApiKeys.AsNoTracking()
                          join d in db.Devices on k.DeviceId equals d.Id
                          where k.UserId == userId && k.DeletedAt == null
                          select new { k.Id, k.Name, k.DeviceId, k.CreatedAt, k.UserTokenGeneration, d.LastSeenAt, d.AccessRevokedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => new ApiKeyView(r.Id, r.Name, r.DeviceId, r.CreatedAt, r.LastSeenAt,
            user is not null && ApiKey.IsValid(deletedAt: null, r.UserTokenGeneration, user.TokenGeneration, user.Disabled, user.IsSystem, r.AccessRevokedAt)))];
    }

    /// <summary><c>false</c> for an unknown, deleted or foreign key.</summary>
    public async Task<bool> DeleteAsync(Guid userId, Guid keyId, IPAddress? address, CancellationToken cancellationToken)
    {
        Guid deviceId;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var found = await db.ApiKeys.AsNoTracking().Where(k => k.Id == keyId && k.UserId == userId && k.DeletedAt == null)
                .Select(k => (Guid?)k.DeviceId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (found is not { } id)
                return false;
            deviceId = id;
        }
        return await devices.RevokeAsync(deviceId, userId, userId, address, cancellationToken).ConfigureAwait(false) != DeviceRevokeOutcome.NotFound;
    }

    public void Dispose()
    {
        foreach (var semaphore in _userLocks)
            semaphore.Dispose();
    }
}
