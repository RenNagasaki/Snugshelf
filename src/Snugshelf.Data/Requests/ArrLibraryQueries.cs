using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Requests;

namespace Snugshelf.Data.Requests;

/// <summary>
/// Held titles for Discover and the request flow (D148): rows of <see cref="ArrLibraryEntry"/> younger than
/// <see cref="ArrLibraryEntry.MaxAge"/>, with the quality derived from the request targets of their instance. Rows of an
/// instance without targets are left out.
/// </summary>
public static class ArrLibraryQueries
{
    /// <summary>Id lists go to the database in blocks of this size (SQLite variable limit).</summary>
    public const int IdChunk = 500;

    /// <summary>Held titles per (kind, TMDB id), with a fixed number of queries per <see cref="IdChunk"/> ids.</summary>
    public static async Task<Dictionary<(DiscoverKind Kind, string TmdbId), List<HeldTitle>>> HeldAsync(
        SnugshelfDbContext db, IReadOnlyCollection<(DiscoverKind Kind, string TmdbId)> keys, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);
        var wanted = keys.ToHashSet();
        var ids = wanted.Select(k => k.TmdbId).Distinct().ToList();
        var rows = new List<ArrLibraryEntry>();
        var cutoff = now - ArrLibraryEntry.MaxAge;
        foreach (var chunk in ids.Chunk(IdChunk))
        {
            rows.AddRange(await db.ArrLibraryEntries.AsNoTracking()
                .Where(e => e.TmdbId != null && chunk.Contains(e.TmdbId) && e.SyncedAt >= cutoff)
                .ToListAsync(cancellationToken).ConfigureAwait(false));
        }
        rows.RemoveAll(r => !wanted.Contains((r.Kind, r.TmdbId!)));
        var held = await ToHeldAsync(db, rows, cancellationToken).ConfigureAwait(false);
        return held.GroupBy(h => (h.Row.Kind, h.Row.TmdbId!)).ToDictionary(g => g.Key, g => g.Select(h => h.Title).ToList());
    }

    /// <summary>Held titles of one title, matched by TMDB id or, when given, by TVDB id.</summary>
    public static async Task<List<HeldTitle>> HeldForTitleAsync(
        SnugshelfDbContext db, DiscoverKind kind, string tmdbId, string? tvdbId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(tmdbId);
        var cutoff = now - ArrLibraryEntry.MaxAge;
        var query = db.ArrLibraryEntries.AsNoTracking().Where(e => e.Kind == kind && e.SyncedAt >= cutoff);
        query = string.IsNullOrEmpty(tvdbId)
            ? query.Where(e => e.TmdbId == tmdbId)
            : query.Where(e => e.TmdbId == tmdbId || e.TvdbId == tvdbId);
        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);
        var held = await ToHeldAsync(db, rows, cancellationToken).ConfigureAwait(false);
        return [.. held.Select(h => h.Title)];
    }

    private static async Task<List<(ArrLibraryEntry Row, HeldTitle Title)>> ToHeldAsync(
        SnugshelfDbContext db, List<ArrLibraryEntry> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var instances = rows.Select(r => r.ArrInstanceId).Distinct().ToList();
        var targets = (await db.ArrRequestTargets.AsNoTracking().Where(t => instances.Contains(t.ArrInstanceId))
                .Select(t => new { t.ArrInstanceId, t.Is4K, t.QualityProfileId, t.AnimeQualityProfileId })
                .ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(t => t.ArrInstanceId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<ArrTargetProfile>)[.. g.Select(t => new ArrTargetProfile(t.Is4K, t.QualityProfileId, t.AnimeQualityProfileId))]);
        var requested4K = (await db.MediaRequests.AsNoTracking()
                .Where(r => r.Is4K && r.QualityProfileId != null && r.ArrInstanceId != null && instances.Contains(r.ArrInstanceId.Value)
                    && (r.Status == MediaRequestStatus.Sent || r.Status == MediaRequestStatus.Available))
                .Select(r => new { Instance = r.ArrInstanceId!.Value, Profile = r.QualityProfileId!.Value })
                .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false))
            .GroupBy(r => r.Instance)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<int>)[.. g.Select(r => r.Profile)]);
        var result = new List<(ArrLibraryEntry, HeldTitle)>();
        foreach (var row in rows)
        {
            if (!targets.TryGetValue(row.ArrInstanceId, out var instanceTargets))
                continue;
            var is4K = ArrLibraryQuality.Of(instanceTargets, requested4K.GetValueOrDefault(row.ArrInstanceId) ?? [], row.QualityProfileId);
            if (is4K is { } quality)
                result.Add((row, new HeldTitle(quality, row.ArrInstanceId, row.EntryId, row.HeldSeasons)));
        }
        return result;
    }
}
