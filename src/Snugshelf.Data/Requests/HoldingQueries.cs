using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Requests;

/// <summary>A holding row found through one of its catalogue id rows.</summary>
public sealed record HoldingMatch(ExternalHolding Holding, CatalogueId CatalogueId);

/// <summary>
/// The row queries behind held titles (D148, decision 7 of plan <c>m8-ext-requests-managers</c>): holdings younger than
/// <see cref="ExternalHolding.MaxAge"/> found by (provider, key) of their <see cref="ExternalHoldingCatalogueId"/> rows, the
/// targets of their services and the overrides of the sent and available UHD requests there. Which match counts and the
/// quality belong to the service's request backend (<c>Snugshelf.Integrations</c> <c>HeldTitles</c>).
/// </summary>
public static class HoldingQueries
{
    /// <summary>Id lists go to the database in blocks of this size (SQLite variable limit).</summary>
    public const int IdChunk = 500;

    /// <summary>
    /// Every fresh holding with a catalogue id row equal to one of <paramref name="ids"/>, once per matching row, with a fixed
    /// number of queries per <see cref="IdChunk"/> keys of a provider.
    /// </summary>
    public static async Task<List<HoldingMatch>> MatchAsync(
        SnugshelfDbContext db, IReadOnlyCollection<CatalogueId> ids, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        var cutoff = now - ExternalHolding.MaxAge;
        var matches = new List<HoldingMatch>();
        foreach (var byProvider in ids.Distinct().GroupBy(i => i.Provider, StringComparer.Ordinal))
        {
            var provider = byProvider.Key;
            foreach (var chunk in byProvider.Select(i => i.Key).Chunk(IdChunk))
            {
                var found = await (
                        from c in db.ExternalHoldingCatalogueIds.AsNoTracking()
                        join h in db.ExternalHoldings.AsNoTracking() on c.HoldingId equals h.Id
                        where c.Provider == provider && chunk.Contains(c.Key) && h.SyncedAt >= cutoff
                        select new { Row = h, c.Key })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                matches.AddRange(found.Select(f => new HoldingMatch(f.Row, CatalogueId.FromStored(provider, f.Key))));
            }
        }
        return matches;
    }

    /// <summary>The request targets of <paramref name="serviceIds"/>.</summary>
    public static async Task<List<ExternalServiceTarget>> TargetsAsync(
        SnugshelfDbContext db, IReadOnlyCollection<Guid> serviceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(serviceIds);
        if (serviceIds.Count == 0)
            return [];
        return await db.ExternalServiceTargets.AsNoTracking().Where(t => serviceIds.Contains(t.ServiceId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Per service of <paramref name="serviceIds"/>: the stored overrides of its sent and available UHD requests, distinct.</summary>
    public static async Task<Dictionary<Guid, List<string>>> UhdRequestOverridesAsync(
        SnugshelfDbContext db, IReadOnlyCollection<Guid> serviceIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(serviceIds);
        if (serviceIds.Count == 0)
            return [];
        var rows = await db.MediaRequests.AsNoTracking()
            .Where(r => r.Is4K && r.TargetSettings != null && r.ServiceId != null && serviceIds.Contains(r.ServiceId.Value)
                && (r.Status == MediaRequestStatus.Sent || r.Status == MediaRequestStatus.Available))
            .Select(r => new { Service = r.ServiceId!.Value, Overrides = r.TargetSettings! })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.Service)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Overrides).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }
}
