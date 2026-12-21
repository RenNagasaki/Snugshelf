using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Requests;

namespace Snugshelf.Data.Requests;

/// <summary>
/// Held titles for Discover and the request flow (D148): rows of <see cref="ExternalHolding"/> younger than
/// <see cref="ExternalHolding.MaxAge"/>, found through their <see cref="ExternalHoldingCatalogueId"/> rows, with the
/// quality derived from the request targets of their service. Rows of a service without targets, and rows whose entry
/// or quality key the *arr code did not write, are left out. Target and request settings are parsed in memory.
/// </summary>
public static class ArrLibraryQueries
{
    /// <summary>Id lists go to the database in blocks of this size (SQLite variable limit).</summary>
    public const int IdChunk = 500;

    /// <summary>Held titles per (kind, catalogue id), with a fixed number of queries per <see cref="IdChunk"/> keys of a provider.</summary>
    public static async Task<Dictionary<(DiscoverKind Kind, CatalogueId CatalogueId), List<HeldTitle>>> HeldAsync(
        SnugshelfDbContext db, IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = keys.ToHashSet();
        var rows = new List<(ExternalHolding Row, CatalogueId Id)>();
        var cutoff = now - ExternalHolding.MaxAge;
        foreach (var byProvider in wanted.GroupBy(k => k.CatalogueId.Provider, StringComparer.Ordinal))
        {
            var provider = byProvider.Key;
            foreach (var chunk in byProvider.Select(k => k.CatalogueId.Key).Distinct().Chunk(IdChunk))
            {
                var found = await (
                        from c in db.ExternalHoldingCatalogueIds.AsNoTracking()
                        join h in db.ExternalHoldings.AsNoTracking() on c.HoldingId equals h.Id
                        where c.Provider == provider && chunk.Contains(c.Key) && h.SyncedAt >= cutoff
                        select new { Row = h, c.Key })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                rows.AddRange(found.Select(f => (f.Row, CatalogueId.FromStored(provider, f.Key))));
            }
        }
        rows.RemoveAll(r => KindOf(r.Row) is not { } kind || !wanted.Contains((kind, r.Id)));
        var held = await ToHeldAsync(db, [.. rows.Select(r => r.Row)], cancellationToken).ConfigureAwait(false);
        return rows.Where(r => held.ContainsKey(r.Row.Id))
            .GroupBy(r => (KindOf(r.Row)!.Value, r.Id))
            .ToDictionary(g => g.Key, g => Ordered(g.Select(r => held[r.Row.Id])));
    }

    /// <summary>Held titles of one title, matched by any of its catalogue ids (its own and its alternate ids, such as tvdb).</summary>
    public static async Task<List<HeldTitle>> HeldForTitleAsync(
        SnugshelfDbContext db, DiscoverKind kind, IReadOnlyCollection<CatalogueId> ids, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return [];
        var cutoff = now - ExternalHolding.MaxAge;
        var contentKind = ExternalContentKinds.ToKey(kind.ToContentKind());
        var holdingIds = new HashSet<Guid>();
        foreach (var byProvider in ids.Distinct().GroupBy(i => i.Provider, StringComparer.Ordinal))
        {
            var provider = byProvider.Key;
            var values = byProvider.Select(i => i.Key).ToList();
            holdingIds.UnionWith(await db.ExternalHoldingCatalogueIds.AsNoTracking().Where(c => c.Provider == provider && values.Contains(c.Key))
                .Select(c => c.HoldingId).ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var rows = new List<ExternalHolding>();
        foreach (var chunk in holdingIds.Chunk(IdChunk))
        {
            rows.AddRange(await db.ExternalHoldings.AsNoTracking()
                .Where(h => h.ContentKind == contentKind && h.SyncedAt >= cutoff && chunk.Contains(h.Id))
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        var held = await ToHeldAsync(db, rows, cancellationToken).ConfigureAwait(false);
        return Ordered(held.Values);
    }

    private static DiscoverKind? KindOf(ExternalHolding row) =>
        ExternalContentKinds.TryParse(row.ContentKind, out var content) ? content.ToDiscoverKind() : null;

    private static List<HeldTitle> Ordered(IEnumerable<HeldTitle> titles) =>
        [.. titles.OrderBy(t => t.InstanceId).ThenBy(t => t.EntryId)];

    private static async Task<Dictionary<Guid, HeldTitle>> ToHeldAsync(
        SnugshelfDbContext db, IReadOnlyCollection<ExternalHolding> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var services = rows.Select(r => r.ServiceId).Distinct().ToList();
        var targets = (await db.ExternalServiceTargets.AsNoTracking().Where(t => services.Contains(t.ServiceId))
                .Select(t => new { t.ServiceId, t.Quality, t.Settings })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(t => t.ServiceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<ArrTargetProfile>)[.. g.Select(t => ProfileOf(t.Quality, t.Settings))]);
        var requested4K = (await db.MediaRequests.AsNoTracking()
                .Where(r => r.Is4K && r.TargetSettings != null && r.ServiceId != null && services.Contains(r.ServiceId.Value)
                    && (r.Status == MediaRequestStatus.Sent || r.Status == MediaRequestStatus.Available))
                .Select(r => new { Service = r.ServiceId!.Value, r.TargetSettings })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(r => (r.Service, Profile: ArrRequestOverrides.Parse(r.TargetSettings)?.QualityProfileId))
            .Where(r => r.Profile is not null)
            .Distinct()
            .GroupBy(r => r.Service)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<int>)[.. g.Select(r => r.Profile!.Value)]);
        var result = new Dictionary<Guid, HeldTitle>();
        foreach (var row in rows)
        {
            if (!targets.TryGetValue(row.ServiceId, out var serviceTargets)
                || !ArrKeys.TryParse(row.ExternalEntryKey, out var entryId)
                || !ArrKeys.TryParse(row.QualityKey, out var profile))
                continue;
            var is4K = ArrLibraryQuality.Of(serviceTargets, requested4K.GetValueOrDefault(row.ServiceId) ?? [], profile);
            if (is4K is { } quality)
                result[row.Id] = new HeldTitle(quality, row.ServiceId, entryId, row.HeldSeasons);
        }
        return result;
    }

    // A target whose settings do not parse still counts for the qualities of its service, with no profile to match.
    private static ArrTargetProfile ProfileOf(string quality, string settings)
    {
        var parsed = ArrTargetSettings.Parse(settings);
        return new ArrTargetProfile(quality == ExternalQuality.Uhd, parsed?.QualityProfileId ?? 0, parsed?.AnimeQualityProfileId);
    }
}
