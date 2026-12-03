using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Security;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Devices;

/// <summary>Result of <see cref="DeviceService.RevokeAsync"/>.</summary>
public enum DeviceRevokeOutcome
{
    Revoked,

    /// <summary>Already revoked (or its key already deleted): nothing changed, no audit.</summary>
    AlreadyRevoked,

    NotFound,
}

/// <summary>
/// Device management (D138 decision 6): the own list, the admin list and the one revocation path every
/// <c>DELETE</c> route takes. A device counts as revoked when <c>AccessRevokedAt</c> is set and no sign-in was made on
/// it afterwards (a login may adopt a signed-out device, D56): no active refresh token.
/// </summary>
public sealed class DeviceService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    AuthRevocation revocation,
    ApiKeyCache keys,
    TimeProvider time)
{
    public const int DefaultLimit = 50;
    public const int MaxLimit = 200;

    private const int MaxAttempts = 3;

    public async Task<IReadOnlyList<DeviceView>> ListOwnAsync(Guid userId, Guid? currentDeviceId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await Rows(db).Where(r => r.Device.UserId == userId && (r.KeyId == null || !r.KeyDeleted))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderByDescending(r => r.Device.LastSeenAt).ThenByDescending(r => r.Device.Id)
            .Select(r => new DeviceView(r.Device.Id, r.Device.Name, r.Device.Platform, r.Device.AppVersion, r.Device.CreatedAt, r.Device.LastSeenAt,
                RevokedAt(r), r.Device.Id == currentDeviceId, r.KeyId))];
    }

    /// <summary>A page of all devices; <c>null</c> for an invalid cursor or limit.</summary>
    public async Task<DevicePage?> ListAllAsync(Guid? userId, bool includeRevoked, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var take = limit ?? DefaultLimit;
        if (take is < 1 or > MaxLimit)
            return null;
        DeviceCursor? after = null;
        if (!string.IsNullOrEmpty(cursor) && (after = DeviceCursor.Decode(cursor)) is null)
            return null;

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = Rows(db);
        if (userId is { } owner)
            rows = rows.Where(r => r.Device.UserId == owner);
        if (!includeRevoked)
            rows = rows.Where(r => r.Device.AccessRevokedAt == null || r.Active);
        if (after is { } c)
        {
            var at = c.LastSeenAt;
            var id = c.Id;
            rows = rows.Where(r => r.Device.LastSeenAt < at || (r.Device.LastSeenAt == at && r.Device.Id.CompareTo(id) < 0));
        }
        var page = await (from r in rows
                          join u in db.Users on r.Device.UserId equals u.Id
                          orderby r.Device.LastSeenAt descending, r.Device.Id descending
                          select new { Row = r, UserName = u.Name })
            .Take(take + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        string? next = null;
        if (page.Count > take)
        {
            page.RemoveRange(take, page.Count - take);
            next = new DeviceCursor(page[^1].Row.Device.LastSeenAt, page[^1].Row.Device.Id).Encode();
        }
        return new DevicePage([.. page.Select(p => new AdminDeviceView(p.Row.Device.Id, p.Row.Device.UserId, p.UserName, p.Row.Device.Name,
            p.Row.Device.Platform, p.Row.Device.AppVersion, p.Row.Device.CreatedAt, p.Row.Device.LastSeenAt, RevokedAt(p.Row), p.Row.KeyId,
            p.Row.KeyId is not null && p.Row.KeyDeleted))], next);
    }

    /// <summary>
    /// Revokes a device (D138 decisions 4 and 6): ends its sign-ins and sessions through
    /// <see cref="AuthRevocation.RevokeDeviceAsync"/>; an API key device also loses its key (<c>ApiKeyDeleted</c>), a plain
    /// device gets <c>DeviceRevoked</c>, both in the same transaction. <paramref name="ownerId"/> restricts to the own
    /// devices (a foreign device is <see cref="DeviceRevokeOutcome.NotFound"/>).
    /// </summary>
    public async Task<DeviceRevokeOutcome> RevokeAsync(Guid deviceId, Guid? ownerId, Guid actorId, IPAddress? address, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var device = await db.Devices.FindAsync([deviceId], cancellationToken).ConfigureAwait(false);
            if (device is null || (ownerId is { } owner && device.UserId != owner))
                return DeviceRevokeOutcome.NotFound;
            var key = await db.ApiKeys.SingleOrDefaultAsync(k => k.DeviceId == deviceId, cancellationToken).ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (key is null ? device.AccessRevokedAt is not null && !await ActiveAsync(db, deviceId, now, cancellationToken).ConfigureAwait(false)
                    : key.DeletedAt is not null)
                return DeviceRevokeOutcome.AlreadyRevoked;

            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var change = await revocation.RevokeDeviceAsync(db, device, cancellationToken).ConfigureAwait(false);
            var detail = new JsonObject { ["deviceId"] = deviceId.ToString() };
            SecurityAuditKind kind;
            if (key is not null)
            {
                key.DeletedAt = now;
                kind = SecurityAuditKind.ApiKeyDeleted;
            }
            else
            {
                detail["platform"] = device.Platform;
                kind = SecurityAuditKind.DeviceRevoked;
            }
            SecurityAuditService.Add(db, new SecurityAuditEntry(kind, detail, device.UserId, actorId, address?.ToString()), now);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException) when (attempt < MaxAttempts)
            {
                // A parallel revocation or login saved the device first: read it again.
                continue;
            }
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            change.Committed();
            if (key is not null)
                keys.Remove(key.Hash);
            return DeviceRevokeOutcome.Revoked;
        }
    }

    private static Task<bool> ActiveAsync(SnugshelfDbContext db, Guid deviceId, DateTimeOffset now, CancellationToken cancellationToken) =>
        db.RefreshTokens.AnyAsync(t => t.DeviceId == deviceId && t.ExpiresAt > now && t.RevokedAt == null && t.ReplacedAt == null, cancellationToken);

    private IQueryable<DeviceRow> Rows(SnugshelfDbContext db)
    {
        var now = time.GetUtcNow();
        var tokens = db.RefreshTokens;
        var apiKeys = db.ApiKeys;
        return db.Devices.AsNoTracking().Select(d => new DeviceRow
        {
            Device = d,
            Active = tokens.Any(t => t.DeviceId == d.Id && t.ExpiresAt > now && t.RevokedAt == null && t.ReplacedAt == null),
            KeyId = apiKeys.Where(k => k.DeviceId == d.Id).Select(k => (Guid?)k.Id).FirstOrDefault(),
            KeyDeleted = apiKeys.Any(k => k.DeviceId == d.Id && k.DeletedAt != null),
        });
    }

    private static DateTimeOffset? RevokedAt(DeviceRow row) => row.Active ? null : row.Device.AccessRevokedAt;

    private sealed class DeviceRow
    {
        public required Device Device { get; init; }

        public bool Active { get; init; }

        public Guid? KeyId { get; init; }

        public bool KeyDeleted { get; init; }
    }
}

/// <summary>Opaque cursor of <c>GET /devices</c>: UTC ticks of <c>LastSeenAt</c> and the id of the last row, base64url.</summary>
public sealed record DeviceCursor(DateTimeOffset LastSeenAt, Guid Id)
{
    private const string Prefix = "d1";

    public string Encode() => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(
        string.Join(':', Prefix, LastSeenAt.UtcTicks.ToString(CultureInfo.InvariantCulture), Id.ToString("N"))));

    public static DeviceCursor? Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(text)).Split(':');
            if (parts.Length != 3 || parts[0] != Prefix
                || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !Guid.TryParseExact(parts[2], "N", out var id))
                return null;
            return new DeviceCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
