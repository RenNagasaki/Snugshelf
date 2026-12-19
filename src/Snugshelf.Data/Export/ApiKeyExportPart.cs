using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Export;

/// <summary>
/// Data export <c>apiKeys</c> (D101, D138, scope <c>Full</c>): name, creation, last use (the device's
/// <c>LastSeenAt</c>), validity and deletion of every key of the user, never the hash.
/// </summary>
public sealed class ApiKeyExportPart : IUserExportPart
{
    public string Key => "apiKeys";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.TokenGeneration, u.Disabled, u.IsSystem })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var keys = await (from key in db.ApiKeys.AsNoTracking()
                          join device in db.Devices on key.DeviceId equals device.Id
                          where key.UserId == userId
                          select new { key.Id, key.Name, key.CreatedAt, key.DeletedAt, key.UserTokenGeneration, device.LastSeenAt, device.AccessRevokedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = new JsonArray();
        foreach (var key in keys.OrderBy(k => k.CreatedAt).ThenBy(k => k.Id))
        {
            var valid = user is not null
                && ApiKey.IsValid(key.DeletedAt, key.UserTokenGeneration, user.TokenGeneration, user.Disabled, user.IsSystem, key.AccessRevokedAt);
            result.Add(new JsonObject
            {
                ["name"] = key.Name,
                ["createdAt"] = key.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
                ["lastUsedAt"] = key.LastSeenAt.ToString("O", CultureInfo.InvariantCulture),
                ["valid"] = valid,
                ["deletedAt"] = key.DeletedAt?.ToString("O", CultureInfo.InvariantCulture),
            });
        }
        return result;
    }
}
