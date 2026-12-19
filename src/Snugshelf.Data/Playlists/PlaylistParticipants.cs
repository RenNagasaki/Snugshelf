using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Items;
using Snugshelf.Data.Export;
using Snugshelf.Data.Items;
using Snugshelf.Data.Users;

namespace Snugshelf.Data.Playlists;

/// <summary>Registrierung der Datenschicht der Playlists (D123), aufgerufen aus <c>AddSnugshelfItemPurge</c>.</summary>
public static class PlaylistDataServices
{
    public static IServiceCollection AddSnugshelfPlaylistData(this IServiceCollection services)
    {
        services.AddSingleton<IItemPurgeParticipant, PlaylistPurgeParticipant>();
        services.AddSingleton<IItemMergeParticipant, PlaylistMergeParticipant>();
        services.AddSingleton<IUserExportPart, PlaylistExportPart>();
        return services;
    }
}

/// <summary>Harte Löschung (D53, D123): Einträge der Batch-Items löschen, lehnt nie ab. Die Playlists selbst bleiben.</summary>
public sealed class PlaylistPurgeParticipant : IItemPurgeParticipant
{
    public string Module => "playlists";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, PurgeReason reason, Guid libraryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, PurgeBatch batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(batch);
        var counters = new PurgeCounters();
        if (batch.ItemIds.Count == 0)
            return counters;
        var ids = batch.ItemIds.ToList();
        var deleted = await db.PlaylistEntries.Where(e => ids.Contains(e.ItemId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
            counters["playlists.entries"] = deleted;
        return counters;
    }
}

/// <summary>
/// Zusammenführen nach D67 (D123): Einträge wandern ans Ziel, lehnt nie ab. Steht das Ziel schon in derselben Playlist,
/// bleibt der Eintrag mit der kleineren Position (Gleichstand: der des Ziels), der andere fällt weg. Erst löschen, dann
/// umhängen, damit der Unique-Index (Playlist, Item) nie verletzt ist.
/// </summary>
public sealed class PlaylistMergeParticipant : IItemMergeParticipant
{
    public string Module => "playlists";

    public Task<IReadOnlyList<string>> LockKeysAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    public Task<PurgeRefusal?> CheckAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken) =>
        Task.FromResult<PurgeRefusal?>(null);

    public async Task<PurgeCounters> ApplyAsync(SnugshelfDbContext db, ItemMerge merge, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(merge);
        var counters = new PurgeCounters();
        long moved = 0, dropped = 0;
        foreach (var pair in merge.Pairs)
        {
            var rows = await db.PlaylistEntries.AsNoTracking()
                .Where(e => e.ItemId == pair.FromItemId || e.ItemId == pair.IntoItemId)
                .Select(e => new { e.Id, e.PlaylistId, e.ItemId, e.Position })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var losers = rows.GroupBy(r => r.PlaylistId)
                .Where(g => g.Select(r => r.ItemId).Distinct().Count() == 2)
                .Select(g =>
                {
                    var from = g.Single(r => r.ItemId == pair.FromItemId);
                    var into = g.Single(r => r.ItemId == pair.IntoItemId);
                    return from.Position < into.Position ? into.Id : from.Id;
                })
                .ToList();
            if (losers.Count > 0)
                dropped += await db.PlaylistEntries.Where(e => losers.Contains(e.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            moved += await db.PlaylistEntries.Where(e => e.ItemId == pair.FromItemId)
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.ItemId, pair.IntoItemId), cancellationToken).ConfigureAwait(false);
        }
        if (moved > 0)
            counters["playlists.entries"] = moved;
        if (dropped > 0)
            counters["playlists.duplicatesDropped"] = dropped;
        return counters;
    }
}

/// <summary>Löschtabelle (ARCHITECTURE §7, D37, D123): Playlists des Users samt Einträgen löschen.</summary>
internal sealed class PlaylistUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["Playlist", "PlaylistEntry"];

    public int Order => 40;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var playlists = db.Playlists.Where(p => p.UserId == context.UserId).Select(p => p.Id);
        await db.PlaylistEntries.Where(e => playlists.Contains(e.PlaylistId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Playlists.Where(p => p.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Merklisten-Einträge aus Discover (D127) gehören nur dem User und werden mit ihm gelöscht.</summary>
internal sealed class WatchlistWishUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = ["WatchlistWish"];

    public int Order => 40;

    public Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        return db.WatchlistWishes.Where(w => w.UserId == context.UserId).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>
/// Datenexport <c>playlists</c> (D101, D123), nur bei <c>scope=full</c>: Der Datei-Import (IMPORT „Datei-Format“) kennt
/// keine Playlists, ein Teil im Scope <c>History</c> würde ihn stillschweigend erweitern. Einträge mit Item-ID, externen
/// IDs und Zeitpunkt, ohne Titel, so gilt D96 auch für Items, die der User nicht mehr sieht.
/// </summary>
public sealed class PlaylistExportPart : IUserExportPart
{
    public string Key => "playlists";

    public UserExportPartScope Scope => UserExportPartScope.Full;

    public async Task<JsonNode> ExportAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var playlists = await db.Playlists.AsNoTracking().Where(p => p.UserId == userId).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.Name, p.CreatedAt, p.UpdatedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var playlistIds = playlists.Select(p => p.Id).ToList();
        var entries = await db.PlaylistEntries.AsNoTracking().Where(e => playlistIds.Contains(e.PlaylistId))
            .OrderBy(e => e.Position).ThenBy(e => e.Id)
            .Select(e => new { e.PlaylistId, e.ItemId, e.AddedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var itemIds = entries.Select(e => e.ItemId).Distinct().ToList();
        var externalIds = (await db.ExternalIds.AsNoTracking().Where(e => itemIds.Contains(e.ItemId))
                .Select(e => new { e.ItemId, e.Provider, e.Value }).ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(e => e.ItemId)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Provider, StringComparer.Ordinal).ToList());
        var byPlaylist = entries.ToLookup(e => e.PlaylistId);
        var result = new JsonArray();
        foreach (var playlist in playlists)
        {
            var items = new JsonArray();
            foreach (var entry in byPlaylist[playlist.Id])
            {
                var ids = new JsonObject();
                foreach (var id in externalIds.GetValueOrDefault(entry.ItemId) ?? [])
                    ids[id.Provider] = id.Value;
                items.Add(new JsonObject
                {
                    ["itemId"] = entry.ItemId.ToString("D"),
                    ["externalIds"] = ids,
                    ["addedAt"] = entry.AddedAt.ToString("O", CultureInfo.InvariantCulture),
                });
            }
            result.Add(new JsonObject
            {
                ["name"] = playlist.Name,
                ["createdAt"] = playlist.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
                ["updatedAt"] = playlist.UpdatedAt.ToString("O", CultureInfo.InvariantCulture),
                ["entries"] = items,
            });
        }
        return result;
    }
}
