using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Export;

namespace Snugshelf.Data.Addons;

/// <summary>
/// Data export <c>addons</c> (scope <c>Full</c>, work package scope item 4):
/// <c>{ "&lt;addonId&gt;": { "user": { key: value }, "userItem": [ { itemId, key, value, updatedAt } ], "&lt;part&gt;": ... } }</c>
/// with the user's store rows and every addon export part. Reserved host rows never appear.
/// </summary>
public sealed class AddonStoreExportPart(IAddonExportParts parts) : IUserExportPart
{
    public const string UserKey = "user";

    public const string UserItemKey = "userItem";

    public string Key => "addons";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        Guid? user = userId;
        var rows = await db.AddonData.AsNoTracking()
            .Where(d => d.UserId == user && !d.Key.StartsWith(AddonStoreService.ReservedKeyPrefix))
            .OrderBy(d => d.AddonId).ThenBy(d => d.ItemId).ThenBy(d => d.Key)
            .Select(d => new { d.AddonId, d.Scope, d.ItemId, d.Key, d.Value, d.UpdatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var result = new JsonObject();
        JsonObject Addon(string addonId)
        {
            if (result[addonId] is JsonObject existing)
                return existing;
            var created = new JsonObject { [UserKey] = new JsonObject(), [UserItemKey] = new JsonArray() };
            result[addonId] = created;
            return created;
        }

        foreach (var row in rows)
        {
            var addon = Addon(row.AddonId);
            if (row.Scope == AddonDataScope.User)
                addon[UserKey]!.AsObject()[row.Key] = JsonNode.Parse(row.Value);
            else
                addon[UserItemKey]!.AsArray().Add(new JsonObject
                {
                    ["itemId"] = row.ItemId,
                    ["key"] = row.Key,
                    ["value"] = JsonNode.Parse(row.Value),
                    ["updatedAt"] = ReviewExportPart.Time(row.UpdatedAt),
                });
        }

        foreach (var part in parts.Parts.OrderBy(p => p.AddonId, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal))
        {
            if (part.Name is UserKey or UserItemKey)
                throw new InvalidOperationException($"Addon {part.AddonId}: the export part name '{part.Name}' is reserved.");
            var content = await AddonFailureException.GuardAsync(part.AddonId, () => part.ExportAsync(userId, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            var addon = Addon(part.AddonId);
            if (addon.ContainsKey(part.Name))
                throw new InvalidOperationException($"Addon {part.AddonId}: two export parts are named '{part.Name}'.");
            addon[part.Name] = content;
        }
        return result;
    }
}
