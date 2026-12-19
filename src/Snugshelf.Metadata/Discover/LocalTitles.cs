using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Requests;
using Snugshelf.Data.Social;

namespace Snugshelf.Metadata.Discover;

/// <summary>A local episode with the sizes of its active versions; numbers are <c>null</c> when the scan found none.</summary>
public sealed record LocalEpisode(int? Season, int? Episode, IReadOnlyList<VersionSize> Versions);

/// <summary>
/// What a viewer has of a catalogue title locally: the oldest visible movie or show, the versions of every visible movie with
/// that id and the episodes of every visible show with it (duplicates in several libraries are merged per episode number).
/// </summary>
public sealed record LocalTitle(DiscoverKind Kind, Guid? ItemId, IReadOnlyList<VersionSize> MovieVersions, IReadOnlyList<LocalEpisode> Episodes)
{
    public static LocalTitle None(DiscoverKind kind) => new(kind, null, [], []);

    /// <summary>
    /// Presence in a quality (D146). Shows with <paramref name="airedEpisodes"/> follow the exact rule per listed season and are
    /// fully present only when every listed season is; without it the card rule applies to the show and each local season.
    /// </summary>
    public TitlePresence Presence(bool is4K, IReadOnlyDictionary<int, IReadOnlyCollection<int>>? airedEpisodes)
    {
        if (Kind == DiscoverKind.Movie)
            return new TitlePresence(RequestAvailability.Movie(MovieVersions, is4K), new Dictionary<int, LocalPresence>(), ItemId);
        if (airedEpisodes is null)
        {
            var seasons = Episodes.Where(e => e.Season is not null).GroupBy(e => e.Season!.Value)
                .ToDictionary(g => g.Key, g => RequestAvailability.ShowCard(g.Select(e => (IReadOnlyCollection<VersionSize>)e.Versions), is4K));
            return new TitlePresence(RequestAvailability.ShowCard(Episodes.Select(e => (IReadOnlyCollection<VersionSize>)e.Versions), is4K), seasons, ItemId);
        }
        var bySeason = new Dictionary<int, LocalPresence>();
        foreach (var (season, aired) in airedEpisodes)
        {
            var local = Episodes.Where(e => e.Season == season && e.Episode is not null)
                .ToDictionary(e => e.Episode!.Value, e => (IReadOnlyCollection<VersionSize>)e.Versions);
            bySeason[season] = RequestAvailability.Season(local, aired, is4K);
        }
        return new TitlePresence(Combine(bySeason.Values), bySeason, ItemId);
    }

    private static LocalPresence Combine(IReadOnlyCollection<LocalPresence> seasons) =>
        seasons.Count > 0 && seasons.All(s => s == LocalPresence.Full) ? LocalPresence.Full
        : seasons.Any(s => s != LocalPresence.None) ? LocalPresence.Partial
        : LocalPresence.None;
}

/// <summary>An open request of a title with its seasons, for the per-season state.</summary>
public sealed record OpenTitleRequest(OpenRequest Request, IReadOnlyList<int>? Seasons);

/// <summary>
/// Reads local presence and open requests for many titles with a fixed number of queries (D146: one query set per Discover
/// page). Items only through <c>VisibleItemsFor</c>; the system view is the admin view over every library.
/// </summary>
public static class LocalTitles
{
    public static async Task<Dictionary<(DiscoverKind Kind, CatalogueId CatalogueId), LocalTitle>> ReadAsync(
        SnugshelfDbContext db, IItemKinds kinds, ItemViewer viewer, IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(keys);
        var result = new Dictionary<(DiscoverKind, CatalogueId), LocalTitle>();
        var ids = keys.Select(k => k.CatalogueId.Key).Distinct().ToList();
        if (ids.Count == 0)
            return result;
        var providers = keys.Select(k => k.CatalogueId.Provider).Distinct().ToList();
        var visible = db.VisibleItemsFor(viewer);
        var titleKinds = kinds.Titles();
        var groupKinds = kinds.WithRole(ItemKindRole.SeriesGroup);
        var entryKinds = kinds.WithRole(ItemKindRole.SeriesEntry);
        // A catalogue id joins its items over ExternalId of the same provider id (D166).
        var tops = await (from e in db.ExternalIds
                          where providers.Contains(e.Provider) && ids.Contains(e.Value)
                          join i in visible on e.ItemId equals i.Id
                          where titleKinds.Contains(i.Kind)
                          orderby i.CreatedAt, i.Id
                          select new { e.Provider, e.Value, i.Kind, i.Id }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var wanted = keys.ToHashSet();
        var topsByKey = tops.Select(t => (Key: (kinds.DiscoverKindOf(t.Kind)!.Value, CatalogueId.FromStored(t.Provider, t.Value)), t.Id))
            .Where(t => wanted.Contains(t.Key))
            .GroupBy(t => t.Key, t => t.Id)
            .ToDictionary(g => g.Key, g => g.ToList());
        var movieIds = topsByKey.Where(t => t.Key.Item1 == DiscoverKind.Movie).SelectMany(t => t.Value).ToList();
        var showIds = topsByKey.Where(t => t.Key.Item1 == DiscoverKind.Show).SelectMany(t => t.Value).Select(id => (Guid?)id).ToList();

        var movieVersions = movieIds.Count == 0
            ? []
            : await db.MediaVersions.AsNoTracking().Where(v => movieIds.Contains(v.ItemId) && v.RemovedAt == null)
                .Select(v => new { v.ItemId, v.Width, v.Height }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var versionsByMovie = movieVersions.GroupBy(v => v.ItemId).ToDictionary(g => g.Key, g => g.Select(v => new VersionSize(v.Width, v.Height)).ToList());

        var episodesByShow = new Dictionary<Guid, List<LocalEpisode>>();
        if (showIds.Count > 0)
        {
            var seasons = visible.Where(s => groupKinds.Contains(s.Kind) && showIds.Contains(s.ParentId));
            var episodes = from e in visible
                           where entryKinds.Contains(e.Kind)
                           join s in seasons on e.ParentId equals (Guid?)s.Id
                           select new { e.Id, ShowId = s.ParentId!.Value, Season = e.ParentIndexNumber ?? s.IndexNumber, Episode = e.IndexNumber };
            var episodeRows = await episodes.ToListAsync(cancellationToken).ConfigureAwait(false);
            var versionRows = await (from v in db.MediaVersions.AsNoTracking()
                                     where v.RemovedAt == null
                                     join e in episodes on v.ItemId equals e.Id
                                     select new { v.ItemId, v.Width, v.Height }).ToListAsync(cancellationToken).ConfigureAwait(false);
            var versionsByEpisode = versionRows.GroupBy(v => v.ItemId).ToDictionary(g => g.Key, g => g.Select(v => new VersionSize(v.Width, v.Height)).ToList());
            foreach (var row in episodeRows)
            {
                if (!episodesByShow.TryGetValue(row.ShowId, out var list))
                    episodesByShow[row.ShowId] = list = [];
                list.Add(new LocalEpisode(row.Season, row.Episode, versionsByEpisode.GetValueOrDefault(row.Id) ?? []));
            }
        }

        foreach (var (key, itemIds) in topsByKey)
        {
            if (key.Item1 == DiscoverKind.Movie)
            {
                result[key] = new LocalTitle(key.Item1, itemIds[0], [.. itemIds.SelectMany(id => versionsByMovie.GetValueOrDefault(id) ?? [])], []);
                continue;
            }
            var merged = itemIds.SelectMany(id => episodesByShow.GetValueOrDefault(id) ?? [])
                .GroupBy(e => e.Season is { } s && e.Episode is { } n ? (object)(s, n) : new object())
                .Select(g => new LocalEpisode(g.First().Season, g.First().Episode, [.. g.SelectMany(e => e.Versions)]))
                .ToList();
            result[key] = new LocalTitle(key.Item1, itemIds[0], [], merged);
        }
        return result;
    }

    /// <summary>Open requests (pending, approved, sent) of the titles, from every user.</summary>
    public static async Task<Dictionary<(DiscoverKind Kind, CatalogueId CatalogueId), List<OpenTitleRequest>>> OpenRequestsAsync(
        SnugshelfDbContext db, IReadOnlyCollection<(DiscoverKind Kind, CatalogueId CatalogueId)> keys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(keys);
        var ids = keys.Select(k => k.CatalogueId.Key).Distinct().ToList();
        if (ids.Count == 0)
            return [];
        var providers = keys.Select(k => k.CatalogueId.Provider).Distinct().ToList();
        var rows = await db.MediaRequests.AsNoTracking().WhereOpen()
            .Where(r => providers.Contains(r.CatalogueProvider) && ids.Contains(r.CatalogueKey))
            .Select(r => new { r.Kind, r.CatalogueProvider, r.CatalogueKey, r.Is4K, r.Status, r.ServiceId, r.ExternalEntryKey, r.CreatedAt, r.Seasons })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => (r.Kind, CatalogueId.FromStored(r.CatalogueProvider, r.CatalogueKey))).ToDictionary(
            g => g.Key,
            g => g.Select(r => new OpenTitleRequest(new OpenRequest(r.Is4K, r.Status, r.ServiceId, EntryOf(r.ExternalEntryKey), r.CreatedAt), r.Seasons)).ToList());
    }

    private static int? EntryOf(string? entryKey) => ArrKeys.TryParse(entryKey, out var entry) ? entry : null;
}
