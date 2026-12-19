using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Export;
using Snugshelf.Data.Items;
using Snugshelf.Data.Security;

namespace Snugshelf.Import.Export;

/// <summary>
/// Datenexport eines Users (IMPORT „Datei-Format“, D96, DSGVO Art. 15), einziger Direktleser von <c>db.Items</c> dieses
/// Plans (steht in <c>ItemVisibilityTests</c>): Items der eigenen Events und Zustände direkt. Was der User nicht (mehr)
/// sieht (Zugriff entzogen, Altersfreigabe, entfernt), nur mit Art, externen IDs und <c>matchable: false</c>, ohne Titel.
/// Geparkte Events und der <c>SourceState</c> ungematchter Quell-Items kommen mit den <c>SourceExternalIds</c> des
/// Quell-Items und <c>matchable: false</c>. Nie Pfade, nie andere User. Geräte, Sessions und Sicherheits-Audit nur bei
/// <see cref="UserExportScope.Full"/>. Weitere Schlüssel tragen Module über <see cref="IUserExportPart"/> bei (D101),
/// Behalten-Markierungen erst mit M4 (bis dahin <c>keeps: []</c>).
/// </summary>
public sealed class UserExporter
{
    public const int FormatVersion = 1;

    /// <summary>Schlüssel des Formats, die kein <see cref="IUserExportPart"/> belegen darf.</summary>
    public static IReadOnlyList<string> ReservedKeys { get; } = ["formatVersion", "exportedAt", "user", "items", "devices", "sessions", "securityAudit"];

    private readonly IDbContextFactory<SnugshelfDbContext> contexts;
    private readonly IItemVisibilityCache visibility;
    private readonly TimeProvider time;
    private readonly IReadOnlyList<IUserExportPart> parts;
    private readonly IItemKinds kinds;

    public UserExporter(
        IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, TimeProvider time, IEnumerable<IUserExportPart> parts, IItemKinds kinds)
    {
        this.kinds = kinds;
        this.contexts = contexts;
        this.visibility = visibility;
        this.time = time;
        this.parts = [.. parts];
        if (this.parts.Select(p => p.Key).FirstOrDefault(k => ReservedKeys.Contains(k, StringComparer.OrdinalIgnoreCase)) is { } reserved)
            throw new InvalidOperationException($"The export key '{reserved}' is reserved by the export format.");
        if (this.parts.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"Two export parts use the key '{twice.Key}'.");
    }

    private const int Chunk = 500;

    /// <summary>Export des Users, <c>null</c> = unbekannt (oder Systemuser).</summary>
    public async Task<UserExport?> ExportAsync(Guid userId, UserExportScope scope, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem).Select(u => new { u.Name, u.Locale })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null)
            return null;

        var states = await db.UserItemStates.AsNoTracking().Where(s => s.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var events = await db.PlayEvents.AsNoTracking().Where(e => e.UserId == userId).OrderBy(e => e.PlayedAt).ThenBy(e => e.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var items = new List<UserExportItem>();
        items.AddRange(await ItemEntriesAsync(db, userId, states, events.Where(e => e.ItemId is not null).ToList(), cancellationToken).ConfigureAwait(false));
        items.AddRange(await SourceEntriesAsync(db, userId, events.Where(e => e.ItemId is null).ToList(), cancellationToken).ConfigureAwait(false));

        var full = scope == UserExportScope.Full;
        var extra = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var part in parts.Where(p => full || p.Scope == UserExportPartScope.History).OrderBy(p => p.Key, StringComparer.Ordinal))
            extra[part.Key] = JsonSerializer.SerializeToElement(await part.ExportAsync(db, userId, cancellationToken).ConfigureAwait(false));
        extra.TryAdd(UserExport.KeepsKey, JsonSerializer.SerializeToElement(new JsonArray()));
        return new UserExport(
            FormatVersion,
            time.GetUtcNow(),
            new UserExportUser(user.Name, user.Locale),
            items,
            full ? await DevicesAsync(db, userId, cancellationToken).ConfigureAwait(false) : null,
            full ? await SessionsAsync(db, userId, cancellationToken).ConfigureAwait(false) : null,
            full ? await AuditAsync(db, userId, cancellationToken).ConfigureAwait(false) : null)
        { Parts = extra };
    }

    /// <summary>Export durch einen Admin: wie <see cref="ExportAsync"/>, dazu Audit <c>UserDataExported</c> (Review Restplan N-7).</summary>
    public async Task<UserExport?> ExportForAdminAsync(Guid userId, UserExportScope scope, Guid actorId, string? ip, CancellationToken cancellationToken)
    {
        var export = await ExportAsync(userId, scope, cancellationToken).ConfigureAwait(false);
        if (export is null)
            return null;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        SecurityAuditService.Add(db, new SecurityAuditEntry(SecurityAuditKind.UserDataExported,
            new JsonObject { ["scope"] = scope == UserExportScope.Full ? "full" : "history" }, UserId: userId, ActorId: actorId, Ip: ip), time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return export;
    }

    private sealed record ItemRow(Guid Id, Guid? ParentId, ItemKind Kind, string Title, int? Year, int? IndexNumber, int? ParentIndexNumber);

    private async Task<List<UserExportItem>> ItemEntriesAsync(
        SnugshelfDbContext db, Guid userId, List<UserItemState> states, List<PlayEvent> events, CancellationToken cancellationToken)
    {
        var ids = states.Select(s => s.ItemId).Union(events.Select(e => e.ItemId!.Value)).Order().ToList();
        if (ids.Count == 0)
            return [];

        var rows = await RowsAsync(db, ids, cancellationToken).ConfigureAwait(false);
        // Eltern der Episoden (Staffel, Serie) für die Serien-IDs.
        var parents = rows.Values.Where(r => r.ParentId is not null).Select(r => r.ParentId!.Value).Distinct().Where(p => !rows.ContainsKey(p)).ToList();
        foreach (var (id, row) in await RowsAsync(db, parents, cancellationToken).ConfigureAwait(false))
            rows[id] = row;
        var grandParents = rows.Values.Where(r => kinds.RoleOf(r.Kind) == ItemKindRole.SeriesGroup && r.ParentId is not null).Select(r => r.ParentId!.Value)
            .Distinct().Where(p => !rows.ContainsKey(p)).ToList();
        foreach (var (id, row) in await RowsAsync(db, grandParents, cancellationToken).ConfigureAwait(false))
            rows[id] = row;
        var externalIds = await ExternalIdsAsync(db, [.. rows.Keys], cancellationToken).ConfigureAwait(false);

        var visible = new HashSet<Guid>();
        if (await visibility.GetViewerAsync(userId, cancellationToken).ConfigureAwait(false) is { } viewer)
        {
            var readable = db.VisibleItemsFor(viewer);
            foreach (var chunk in ids.Chunk(Chunk))
                visible.UnionWith(await readable.Where(i => chunk.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false));
        }

        var stateByItem = states.ToDictionary(s => s.ItemId);
        var eventsByItem = events.GroupBy(e => e.ItemId!.Value).ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<UserExportItem>(ids.Count);
        foreach (var id in ids)
        {
            if (!rows.TryGetValue(id, out var row))
                continue;
            var own = externalIds.GetValueOrDefault(id) ?? new Dictionary<string, string>();
            JsonObject? show = null;
            int? season = null, episode = null;
            if (kinds.RoleOf(row.Kind) == ItemKindRole.SeriesEntry)
            {
                season = row.ParentIndexNumber;
                episode = row.IndexNumber;
                if (ShowOf(rows, row) is { } showId && externalIds.GetValueOrDefault(showId) is { } showIds)
                    show = new JsonObject { ["externalIds"] = ToJson(showIds) };
            }
            var seen = visible.Contains(id);
            var state = stateByItem.GetValueOrDefault(id);
            result.Add(new UserExportItem(
                row.Kind,
                own,
                show,
                season,
                episode,
                seen ? row.Title : null,
                seen ? row.Year : null,
                seen && (own.Count > 0 || show is not null),
                state?.Watched,
                state?.WatchedChangedAt,
                state?.PositionTicks,
                state?.Rating,
                state?.Favorite,
                null,
                null,
                [.. (eventsByItem.GetValueOrDefault(id) ?? []).Select(e => new UserExportPlay(e.PlayedAt, e.Origin))],
                state?.WatchlistAddedAt));
        }
        return result;
    }

    /// <summary>
    /// Geparkte Events und Records ungematchter Quell-Items, je Quell-Item ein Eintrag mit <c>matchable: false</c>. Geparkte
    /// Events, deren Quell-Item fehlt, je Quelle und Schlüssel ein Eintrag ohne <c>kind</c> (D101), der Schlüssel selbst nie.
    /// </summary>
    private static async Task<List<UserExportItem>> SourceEntriesAsync(SnugshelfDbContext db, Guid userId, List<PlayEvent> parked, CancellationToken cancellationToken)
    {
        var records = await (from r in db.ImportRecords.AsNoTracking()
                             join s in db.ImportSourceItems.AsNoTracking() on r.ImportSourceItemId equals s.Id
                             where r.UserId == userId && s.Status != ImportMatchStatus.Matched
                             select new { s.Id, r.SourceState }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var bySource = parked.GroupBy(e => (e.ImportSourceId!.Value, e.SourceItemKey!)).ToDictionary(g => g.Key, g => g.ToList());
        var sourceIds = bySource.Keys.Select(k => k.Item1).Distinct().ToList();
        var keys = bySource.Keys.Select(k => k.Item2).Distinct().ToList();
        var recordIds = records.Select(r => r.Id).ToList();

        var sourceItems = new Dictionary<Guid, ImportSourceItem>();
        foreach (var chunk in keys.Chunk(Chunk))
        {
            foreach (var item in await db.ImportSourceItems.AsNoTracking()
                .Where(s => sourceIds.Contains(s.ImportSourceId) && chunk.Contains(s.SourceItemKey)).ToListAsync(cancellationToken).ConfigureAwait(false))
                sourceItems[item.Id] = item;
        }
        foreach (var chunk in recordIds.Chunk(Chunk))
        {
            foreach (var item in await db.ImportSourceItems.AsNoTracking().Where(s => chunk.Contains(s.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
                sourceItems[item.Id] = item;
        }

        var stateBySourceItem = records.ToDictionary(r => r.Id, r => r.SourceState);
        var result = new List<UserExportItem>();
        foreach (var item in sourceItems.Values.OrderBy(s => s.Id))
        {
            var plays = bySource.GetValueOrDefault((item.ImportSourceId, item.SourceItemKey)) ?? [];
            var state = stateBySourceItem.TryGetValue(item.Id, out var json) ? ImportedSourceState.FromJson(json) : null;
            if (plays.Count == 0 && state is null)
                continue;
            result.Add(new UserExportItem(
                item.Kind.ExportKind(),
                null,
                null,
                null,
                null,
                item.Title,
                item.Year,
                false,
                null,
                null,
                null,
                null,
                null,
                JsonNode.Parse(item.SourceExternalIds) as JsonObject ?? [],
                state,
                [.. plays.Select(e => new UserExportPlay(e.PlayedAt, e.Origin))]));
        }
        var known = sourceItems.Values.Select(s => (s.ImportSourceId, s.SourceItemKey)).ToHashSet();
        foreach (var (_, plays) in bySource.Where(g => !known.Contains(g.Key)).OrderBy(g => g.Value[0].PlayedAt).ThenBy(g => g.Value[0].Id))
        {
            result.Add(new UserExportItem(null, null, null, null, null, null, null, false, null, null, null, null, null, [], null,
                [.. plays.Select(e => new UserExportPlay(e.PlayedAt, e.Origin))]));
        }
        return result;
    }

    private static async Task<Dictionary<Guid, ItemRow>> RowsAsync(SnugshelfDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var rows = new Dictionary<Guid, ItemRow>();
        foreach (var chunk in ids.Chunk(Chunk))
        {
            var found = await db.Items.AsNoTracking().Where(i => chunk.Contains(i.Id))
                .Select(i => new ItemRow(i.Id, i.ParentId, i.Kind, i.Title, i.Year, i.IndexNumber, i.ParentIndexNumber))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in found)
                rows[row.Id] = row;
        }
        return rows;
    }

    private static async Task<Dictionary<Guid, Dictionary<string, string>>> ExternalIdsAsync(SnugshelfDbContext db, List<Guid> ids, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var chunk in ids.Chunk(Chunk))
        {
            var found = await db.ExternalIds.AsNoTracking().Where(e => chunk.Contains(e.ItemId))
                .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var row in found.OrderBy(r => r.Provider, StringComparer.Ordinal).ThenBy(r => r.Value, StringComparer.Ordinal))
            {
                if (!result.TryGetValue(row.ItemId, out var byProvider))
                    result[row.ItemId] = byProvider = new Dictionary<string, string>(StringComparer.Ordinal);
                byProvider.TryAdd(row.Provider, row.Value);
            }
        }
        return result;
    }

    private Guid? ShowOf(Dictionary<Guid, ItemRow> rows, ItemRow episode)
    {
        if (episode.ParentId is not { } parentId || !rows.TryGetValue(parentId, out var parent))
            return null;
        if (kinds.RoleOf(parent.Kind) == ItemKindRole.Series)
            return parent.Id;
        return parent.ParentId is { } showId && rows.TryGetValue(showId, out var show) && kinds.RoleOf(show.Kind) == ItemKindRole.Series ? show.Id : null;
    }

    private static JsonObject ToJson(Dictionary<string, string> ids)
    {
        var json = new JsonObject();
        foreach (var (provider, value) in ids)
            json[provider] = value;
        return json;
    }

    private static async Task<IReadOnlyList<JsonObject>> DevicesAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var devices = await db.Devices.AsNoTracking().Where(d => d.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. devices.OrderBy(d => d.CreatedAt).ThenBy(d => d.Id).Select(d => new JsonObject
            {
                ["id"] = d.Id,
                ["name"] = d.Name,
                ["platform"] = d.Platform,
                ["appVersion"] = d.AppVersion,
                ["createdAt"] = d.CreatedAt,
                ["lastSeenAt"] = d.LastSeenAt,
                ["accessRevokedAt"] = d.AccessRevokedAt,
            }),
        ];
    }

    private static async Task<IReadOnlyList<JsonObject>> SessionsAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var sessions = await db.PlaybackSessions.AsNoTracking().Where(s => s.UserId == userId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. sessions.OrderBy(s => s.StartedAt).ThenBy(s => s.Id).Select(s => new JsonObject
            {
                ["id"] = s.Id,
                ["deviceId"] = s.DeviceId,
                ["itemId"] = s.ItemId,
                ["mode"] = s.Mode.ToString(),
                ["isRemote"] = s.IsRemote,
                ["positionTicks"] = s.PositionTicks,
                ["startedAt"] = s.StartedAt,
                ["lastStreamedAt"] = s.LastStreamedAt,
                ["endedAt"] = s.EndedAt,
                ["endReason"] = s.EndReason?.ToString(),
            }),
        ];
    }

    /// <summary>Einträge mit seiner <c>UserId</c> oder ihm als <c>ActorId</c>, der jeweils andere Beteiligte nur als <c>other</c>.</summary>
    private static async Task<IReadOnlyList<JsonObject>> AuditAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.SecurityAudits.AsNoTracking().Where(a => a.UserId == userId || a.ActorId == userId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return
        [
            .. rows.OrderBy(a => a.At).ThenBy(a => a.Id).Select(a => new JsonObject
            {
                ["kind"] = a.Kind.Value,
                ["at"] = a.At,
                ["user"] = Party(a.UserId, userId),
                ["actor"] = Party(a.ActorId, userId),
                ["ip"] = a.Ip,
                ["detail"] = ParseDetail(a.Detail),
            }),
        ];
    }

    private static string? Party(Guid? id, Guid self) => id is null ? null : id == self ? "self" : "other";

    private static JsonNode? ParseDetail(string detail)
    {
        try
        {
            return JsonNode.Parse(detail);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
