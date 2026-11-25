using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Export;

namespace Snugshelf.Data.Cleanup;

/// <summary>
/// Datenexport <c>keeps</c> (D101, IMPORT „Datei-Format“): eigene Behalten-Markierungen mit Item-ID, Art, externen IDs,
/// <c>locked</c>, Ablauf und Notiz. Ohne Titel, so gilt D96 auch für Items, die der User nicht mehr sieht.
/// </summary>
public sealed class KeepExportPart : IUserExportPart
{
    public string Key => "keeps";

    public UserExportPartScope Scope => UserExportPartScope.History;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var marks = await (from mark in db.KeepMarks.AsNoTracking()
                           join item in db.Items on mark.ItemId equals item.Id
                           where mark.UserId == userId
                           orderby mark.CreatedAt, mark.Id
                           select new { mark.ItemId, item.Kind, mark.Locked, mark.Reason, mark.ExpiresAt, mark.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var itemIds = marks.Select(m => m.ItemId).Distinct().ToList();
        var externalIds = (await db.ExternalIds.AsNoTracking().Where(e => itemIds.Contains(e.ItemId))
                .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(e => e.ItemId)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Provider, StringComparer.Ordinal).ToList());
        var result = new JsonArray();
        foreach (var mark in marks)
        {
            var ids = new JsonObject();
            foreach (var id in externalIds.GetValueOrDefault(mark.ItemId) ?? [])
                ids[id.Provider] = id.Value;
            result.Add(new JsonObject
            {
                ["itemId"] = mark.ItemId.ToString("D"),
                ["kind"] = mark.Kind.ToString(),
                ["externalIds"] = ids,
                ["locked"] = mark.Locked,
                ["reason"] = mark.Reason,
                ["expiresAt"] = mark.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture),
                ["createdAt"] = mark.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            });
        }
        return result;
    }
}
