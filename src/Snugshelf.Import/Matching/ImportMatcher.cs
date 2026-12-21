using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Paths;
using Snugshelf.Data;

namespace Snugshelf.Import.Matching;

/// <summary>
/// Matching-Kern (D93, Vertrag <see cref="IImportMatcher"/>). Liest je <see cref="MatchScope"/> einmal die aktiven Items der
/// Bibliothek samt externen IDs, Nummern und rückwärts gemappten Pfaden (Review M-1) und hält sie im Speicher. Deshalb
/// eine Instanz je Lauf (transient registriert, nie als Singleton halten): Ein späterer Lauf sähe sonst alte Items.
/// Nicht threadsicher, ein Lauf matcht nacheinander. Items count as the import kind of their role
/// (<see cref="ImportItemKinds.ImportKindOf"/>, D165); items without one (clips, unregistered kinds) never match.
/// </summary>
public sealed class ImportMatcher(IPathMapper paths, IItemKinds kinds, IMetadataProviderRegistry providers) : IImportMatcher
{
    public const string ByExternalId = "externalId";
    public const string ByShowEpisode = "showEpisode";
    public const string ByPath = "path";

    private readonly Dictionary<string, LibraryIndex> _cache = new(StringComparer.Ordinal);

    public async Task<MatchOutcome> MatchAsync(SnugshelfDbContext db, SourceSnapshot snapshot, MatchScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(scope);
        var cacheKey = CacheKey(scope);
        if (!_cache.TryGetValue(cacheKey, out var index))
        {
            index = await LoadAsync(db, scope, cancellationToken).ConfigureAwait(false);
            _cache[cacheKey] = index;
        }
        return Match(index, snapshot, scope);
    }

    private static string CacheKey(MatchScope scope) =>
        string.Join('\u001f', [scope.LibraryId.ToString("N"), scope.FileNumbering, scope.Platform.ToString(),
            .. scope.PathMappings.Select(m => m.From + '\u001e' + m.To)]);

    private static MatchOutcome Match(LibraryIndex index, SourceSnapshot snapshot, MatchScope scope)
    {
        if (!index.Exists)
            return MatchOutcome.Unmatched;
        var kind = snapshot.Kind;
        var skipped = false;

        // Stufe 1: eigene externe ID, bei Episoden nur bei passender Ordnung und nur der Anbieter dieser Ordnung (D93, R-M3).
        var hits = new HashSet<Guid>();
        foreach (var (provider, value) in snapshot.ExternalIds)
        {
            if (string.IsNullOrEmpty(value) || !index.External.TryGetValue((kind, provider.ToLowerInvariant(), value), out var found))
                continue;
            foreach (var id in found)
            {
                if (kind == ImportItemKind.Episode && !IdCounts(index, id, snapshot, provider))
                {
                    skipped = true;
                    continue;
                }
                hits.Add(id);
            }
        }
        if (Decide(hits, ByExternalId) is { } byId)
            return byId;

        // Stufe 2: Serien-ID + Staffel + Episode, nur mit vergleichbarer Nummerierung (R-N2: ohne Numbering übersprungen).
        if (kind == ImportItemKind.Episode && snapshot.Episode is { Numbering: { Length: > 0 } numbering } episode
            && EpisodeOrderingRules.NumbersComparable(numbering, scope.FileNumbering))
        {
            hits.Clear();
            foreach (var (provider, value) in episode.ShowExternalIds)
            {
                if (string.IsNullOrEmpty(value) || !index.External.TryGetValue((ImportItemKind.Show, provider.ToLowerInvariant(), value), out var shows))
                    continue;
                foreach (var show in shows)
                {
                    if (index.Episodes.TryGetValue((show, episode.Season, episode.Episode), out var episodes))
                        hits.UnionWith(episodes);
                }
            }
            if (Decide(hits, ByShowEpisode) is { } byNumbers)
                return byNumbers;
        }

        // Stufe 3: Pfad, rückwärts gemappt (lokal → fremd → Vergleichsschlüssel).
        if (snapshot.SourcePath is { Length: > 0 } path && index.Paths.TryGetValue(path, out var byPath))
        {
            hits.Clear();
            hits.UnionWith(byPath.Where(p => p.Kind == kind).Select(p => p.ItemId));
            if (Decide(hits, ByPath) is { } matched)
                return matched;
        }

        return skipped ? new MatchOutcome(ImportMatchStatus.Conflict, null, [], null) : MatchOutcome.Unmatched;
    }

    private static MatchOutcome? Decide(HashSet<Guid> hits, string by) => hits.Count switch
    {
        0 => null,
        1 => new MatchOutcome(ImportMatchStatus.Matched, hits.First(), [], by),
        _ => new MatchOutcome(ImportMatchStatus.Conflict, null, [.. hits.Order()], by),
    };

    private static bool IdCounts(LibraryIndex index, Guid episodeId, SourceSnapshot snapshot, string provider)
    {
        if (snapshot.Episode?.Ordering is not { Length: > 0 } ordering || index.IdsFollow(episodeId) is not { } follows)
            return false;
        return ordering == follows && string.Equals(EpisodeOrderingRules.ProviderOf(follows), provider, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<LibraryIndex> LoadAsync(SnugshelfDbContext db, MatchScope scope, CancellationToken cancellationToken)
    {
        var libraryId = scope.LibraryId;
        var library = await db.Libraries.AsNoTracking().Where(l => l.Id == libraryId)
            .Select(l => new { l.Type, l.Settings, l.DeletingAt }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (library is null || library.DeletingAt is not null)
            return LibraryIndex.Missing;

        var series = kinds.WithRole(ItemKindRole.Series);
        var items = (await db.Items.AsNoTracking().Where(i => i.LibraryId == libraryId && i.RemovedAt == null)
            .Select(i => new { i.Id, i.Kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber, Extra = series.Contains(i.Kind) ? i.ExtraJson : null })
            .ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(i => kinds.ImportKindOf(i.Kind) is { } kind ? new ItemRow(i.Id, kind, i.ParentId, i.IndexNumber, i.ParentIndexNumber, i.Extra) : null)
            .OfType<ItemRow>().ToList();
        var ids = await (from e in db.ExternalIds.AsNoTracking()
                         join i in db.Items.AsNoTracking() on e.ItemId equals i.Id
                         where i.LibraryId == libraryId && i.RemovedAt == null
                         select new { e.ItemId, i.Kind, e.Provider, e.Value })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var files = await (from f in db.MediaFiles.AsNoTracking()
                           join v in db.MediaVersions.AsNoTracking() on f.MediaVersionId equals v.Id
                           join i in db.Items.AsNoTracking() on v.ItemId equals i.Id
                           where i.LibraryId == libraryId && i.RemovedAt == null && v.RemovedAt == null
                           select new { i.Id, i.Kind, f.Path })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var settings = ParseObject(library.Settings);
        var index = new LibraryIndex(true, settings, scope.FileNumbering, providers.DefaultOrdering(library.Type, settings));
        var byId = items.ToDictionary(i => i.Id);
        foreach (var id in ids)
        {
            if (kinds.ImportKindOf(id.Kind) is { } kind)
                index.AddExternal(kind, id.Provider.ToLowerInvariant(), id.Value, id.ItemId);
        }
        foreach (var item in items.Where(i => i.Kind == ImportItemKind.Episode))
        {
            if (ShowOf(byId, item) is not { } show)
                continue;
            index.ShowOfEpisode[item.Id] = show.Id;
            index.ShowExtra.TryAdd(show.Id, ParseObject(show.Extra));
            var season = item.ParentIndexNumber ?? (item.ParentId is { } p && byId.TryGetValue(p, out var parent) && parent.Kind == ImportItemKind.Season ? parent.IndexNumber : null);
            if (season is { } s && item.IndexNumber is { } e)
            {
                index.Numbers[item.Id] = (s, e);
                index.AddEpisode(show.Id, s, e, item.Id);
            }
        }
        foreach (var file in files)
        {
            if (kinds.ImportKindOf(file.Kind) is not { } kind || paths.ToForeign(file.Path, scope.PathMappings) is not { Length: > 0 } foreign)
                continue;
            index.AddPath(SourcePaths.Key(foreign, scope.Platform), kind, file.Id);
        }
        return index;
    }

    private static ItemRow? ShowOf(Dictionary<Guid, ItemRow> byId, ItemRow episode)
    {
        var current = episode;
        for (var depth = 0; depth < 3 && current.ParentId is { } parentId && byId.TryGetValue(parentId, out var parent); depth++)
        {
            if (parent.Kind == ImportItemKind.Show)
                return parent;
            current = parent;
        }
        return null;
    }

    private static JsonObject? ParseObject(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ItemRow(Guid Id, ImportItemKind Kind, Guid? ParentId, int? IndexNumber, int? ParentIndexNumber, string? Extra);

    /// <summary><paramref name="defaultOrdering"/>: the library's ordering without a stored value (D169 (8)).</summary>
    private sealed class LibraryIndex(bool exists, JsonObject? librarySettings, string fileNumbering, string defaultOrdering)
    {
        public static LibraryIndex Missing { get; } = new(false, null, EpisodeOrderingRules.DefaultFileNumbering, EpisodeOrderingRules.File);

        private readonly Dictionary<Guid, string> _idsFollow = [];

        public bool Exists { get; } = exists;

        public Dictionary<(ImportItemKind Kind, string Provider, string Value), List<Guid>> External { get; } = [];

        public Dictionary<(Guid Show, int Season, int Episode), List<Guid>> Episodes { get; } = [];

        public Dictionary<string, List<(ImportItemKind Kind, Guid ItemId)>> Paths { get; } = new(StringComparer.Ordinal);

        public Dictionary<Guid, Guid> ShowOfEpisode { get; } = [];

        public Dictionary<Guid, JsonObject?> ShowExtra { get; } = [];

        public Dictionary<Guid, (int Season, int Episode)> Numbers { get; } = [];

        public void AddExternal(ImportItemKind kind, string provider, string value, Guid itemId) => Add(External, (kind, provider, value), itemId);

        public void AddEpisode(Guid show, int season, int episode, Guid itemId) => Add(Episodes, (show, season, episode), itemId);

        public void AddPath(string key, ImportItemKind kind, Guid itemId)
        {
            if (!Paths.TryGetValue(key, out var list))
                Paths[key] = list = [];
            if (!list.Contains((kind, itemId)))
                list.Add((kind, itemId));
        }

        /// <summary>Paar, dem die Episoden-IDs der Serie des Items folgen (Cache je Serie), <c>null</c> ohne Serie.</summary>
        public string? IdsFollow(Guid episodeId)
        {
            if (!ShowOfEpisode.TryGetValue(episodeId, out var show))
                return null;
            if (!_idsFollow.TryGetValue(show, out var follows))
            {
                follows = EpisodeOrderingRules.IdsFollow(EpisodeOrderingRules.Effective(librarySettings, ShowExtra.GetValueOrDefault(show), defaultOrdering), fileNumbering);
                _idsFollow[show] = follows;
            }
            return follows;
        }

        private static void Add<TKey>(Dictionary<TKey, List<Guid>> map, TKey key, Guid itemId)
            where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            if (!list.Contains(itemId))
                list.Add(itemId);
        }
    }
}
