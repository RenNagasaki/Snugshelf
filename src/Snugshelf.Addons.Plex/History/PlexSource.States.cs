using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

internal sealed partial class PlexSource
{
    /// <summary>Most rating keys asked one by one; for more, the whole history of the account is read once and filtered.</summary>
    internal const int MaxHistoryRequests = 200;

    /// <summary>Most ids per <c>GET /library/metadata/{ids}</c>.</summary>
    private const int MetadataBatch = 50;

    private async IAsyncEnumerable<ImportState> ReadStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query, PlexStep step)
    {
        var libraries = query.LibraryKeys.ToHashSet(StringComparer.Ordinal);
        if (libraries.Count == 0)
            yield break;
        var wanted = query.SourceItemKeys?.ToHashSet(StringComparer.Ordinal);
        var since = query.Since?.ToUnixTimeSeconds();

        // The history sync calls this alone after a restart, so the map is loaded here when the cache lacks it (R-H1).
        var kinds = (await ReadLibrariesAsync(connection, connection.Token, step.Token).ConfigureAwait(false)).ToDictionary(l => l.Key, l => l.Kind, StringComparer.Ordinal);
        var indexes = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var library in libraries)
            indexes[library] = cache.Index(connection, library) ?? await LoadIndexAsync(connection, library, kinds, step.Token).ConfigureAwait(false);

        var plays = await ReadPlaysAsync(connection, account, libraries, wanted, indexes, kinds, since, query.Counters, step.Token).ConfigureAwait(false);

        var listing = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (account.Access == ImportAccountAccess.Full)
        {
            var token = await AccountTokenAsync(connection, account, step.Token).ConfigureAwait(false);
            var visible = account.Key == PlexMapping.OwnerAccountKey
                ? libraries
                : (await ReadLibrariesAsync(connection, token, step.Token).ConfigureAwait(false)).Select(l => l.Key).Where(libraries.Contains).ToHashSet(StringComparer.Ordinal);
            await foreach (var (key, entry) in ReadListingAsync(connection, token, visible, wanted, indexes, kinds, step.Token).ConfigureAwait(false))
                listing[key] = entry;
        }

        foreach (var key in listing.Keys.Union(plays.Keys).Order(StringComparer.Ordinal))
        {
            if (wanted is not null && !wanted.Contains(key))
                continue;
            var itemPlays = plays.GetValueOrDefault(key) ?? [];
            var isListed = listing.TryGetValue(key, out var entry);
            var state = isListed ? FromListing(key, entry, itemPlays) : FromHistory(key, itemPlays);
            if (state is null)
                continue;
            if (since is { } from && itemPlays.Count == 0 && !(isListed && ChangedSince(entry, from)))
                continue;
            yield return state;
        }
    }

    /// <summary>Loads the map <c>ratingKey</c> to item key of a library from the owner's list. Its failure is an outage, never fewer plays.</summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadIndexAsync(
        ImportConnection connection, string library, Dictionary<string, string> kinds, CancellationToken cancellationToken)
    {
        if (!kinds.TryGetValue(library, out var kind))
            throw new ImportSourceUnavailableException(ImportFailureReason.Unreachable, $"The server has no library {library}.");
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (var entry in client.GetPagedAsync(connection.Url, connection.Token, ListingPath(library, kind), PageSize, cancellationToken).ConfigureAwait(false))
        {
            var ratingKey = PlexJson.Str(entry, "ratingKey");
            if (!string.IsNullOrEmpty(ratingKey) && PlexMapping.SourceItemKey(library, PlexJson.Str(entry, "guid"), ratingKey) is { } key)
                index[ratingKey] = key;
        }
        cache.SetIndex(connection, library, index);
        return index;
    }

    /// <summary>
    /// The plays of the account through the owner (<c>history/all</c>, only <c>viewType</c> 0) per item key. Without a
    /// <c>ratingKey</c> an entry counts as <see cref="ImportReadCounters.AddPlaysWithoutSourceItem"/>, one that cannot be mapped as
    /// <see cref="ImportReadCounters.AddSkippedEntries"/>.
    /// </summary>
    private async Task<Dictionary<string, List<ImportPlay>>> ReadPlaysAsync(
        ImportConnection connection, ImportAccount account, HashSet<string> libraries, HashSet<string>? wanted,
        Dictionary<string, IReadOnlyDictionary<string, string>> indexes, Dictionary<string, string> kinds, long? since,
        ImportReadCounters? counters, CancellationToken cancellationToken)
    {
        var all = "status/sessions/history/all?accountID=" + Escape(account.Key) + (since is { } s ? "&viewedAt%3E=" + s.ToString(CultureInfo.InvariantCulture) : "");
        List<string> requests = [all];
        HashSet<string>? only = null;
        if (wanted is not null)
        {
            var ratingKeys = RatingKeysOf(wanted, indexes);
            if (ratingKeys.Count > MaxHistoryRequests)
                only = ratingKeys.ToHashSet(StringComparer.Ordinal);
            else
                requests = [.. ratingKeys.Select(k => all + "&metadataItemID=" + Escape(k))];
        }

        var plays = new Dictionary<string, List<ImportPlay>>(StringComparer.Ordinal);
        var reloaded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            await foreach (var entry in client.GetPagedAsync(connection.Url, connection.Token, request, PageSize, cancellationToken).ConfigureAwait(false))
            {
                var ratingKey = PlexJson.Str(entry, "ratingKey");
                if (only is not null && (ratingKey is null || !only.Contains(ratingKey)))
                    continue;
                if (PlexJson.Long(entry, "viewType") is { } viewType && viewType != 0)
                    continue;
                if (PlexJson.Str(entry, "accountID") is { } id && id != account.Key)
                    continue;
                var section = PlexJson.Str(entry, "librarySectionID");
                if (section is null || !libraries.Contains(section))
                    continue;
                if (string.IsNullOrEmpty(ratingKey))
                {
                    counters?.AddPlaysWithoutSourceItem();
                    continue;
                }
                if (!indexes[section].TryGetValue(ratingKey, out var key) && reloaded.Add(section))
                {
                    // A new item or a changed match in Plex: the map is reloaded once per library and call.
                    indexes[section] = await LoadIndexAsync(connection, section, kinds, cancellationToken).ConfigureAwait(false);
                    indexes[section].TryGetValue(ratingKey, out key);
                }
                if (key is null || PlexJson.Long(entry, "viewedAt") is not { } viewedAt || PlexJson.TimeOf(viewedAt) is not { } playedAt
                    || PlexMapping.SourceKey(PlexJson.Str(entry, "historyKey"), viewedAt) is not { } sourceKey)
                {
                    counters?.AddSkippedEntries();
                    continue;
                }
                if (since is { } from && viewedAt <= from)
                    continue;
                if (!plays.TryGetValue(key, out var list))
                    plays[key] = list = [];
                list.Add(new ImportPlay(sourceKey, playedAt));
            }
        }
        return plays;
    }

    private static List<string> RatingKeysOf(HashSet<string> wanted, Dictionary<string, IReadOnlyDictionary<string, string>> indexes) =>
        [.. indexes.Values.SelectMany(i => i).Where(p => wanted.Contains(p.Value)).Select(p => p.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The entries of the library lists read with the account's token, which carry its own state.</summary>
    private async IAsyncEnumerable<(string Key, JsonElement Entry)> ReadListingAsync(
        ImportConnection connection, string token, HashSet<string> libraries, HashSet<string>? wanted,
        Dictionary<string, IReadOnlyDictionary<string, string>> indexes, Dictionary<string, string> kinds,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (wanted is not null)
        {
            var ratingKeys = indexes.Where(i => libraries.Contains(i.Key))
                .SelectMany(i => i.Value).Where(p => wanted.Contains(p.Value)).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
            foreach (var batch in ratingKeys.Chunk(MetadataBatch))
            {
                var path = "library/metadata/" + string.Join(",", batch.Select(Escape)) + "?includeGuids=1";
                var container = await client.GetJsonAsync(connection.Url, token, path, cancellationToken).ConfigureAwait(false);
                foreach (var entry in PlexJson.Array(container, "Metadata"))
                {
                    var section = PlexJson.Str(entry, "librarySectionID") ?? PlexJson.Str(container, "librarySectionID");
                    if (section is not null && libraries.Contains(section) && PlexMapping.SourceItemKey(section, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is { } key)
                        yield return (key, entry);
                }
            }
            yield break;
        }

        foreach (var library in libraries.Order(StringComparer.Ordinal))
        {
            if (!kinds.TryGetValue(library, out var kind))
                continue;
            var type = kind == ImportItemKinds.Show ? "episode" : "movie";
            await foreach (var entry in client.GetPagedAsync(connection.Url, token, ListingPath(library, kind), PageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") == type && PlexMapping.SourceItemKey(library, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is { } key)
                    yield return (key, entry);
            }
        }
    }

    /// <summary>
    /// IMPORT "What <c>viewCount</c> and the history count": <c>viewCount</c> is the play count, <c>lastViewedAt</c> the watch time
    /// only with <c>viewCount</c> above 0, else the last play is the latest of the history. <c>null</c> without state and plays.
    /// </summary>
    private static ImportState? FromListing(string key, JsonElement entry, List<ImportPlay> plays)
    {
        var viewCount = PlexJson.Count(entry, "viewCount");
        var offset = PlexMapping.Ticks(PlexJson.Long(entry, "viewOffset"));
        var rating = PlexMapping.Rating(PlexJson.Double(entry, "userRating"));
        if (viewCount == 0 && offset == 0 && rating is null && plays.Count == 0)
            return null;
        var lastViewed = PlexJson.Time(entry, "lastViewedAt");
        var lastPlay = plays.Count > 0 ? plays.Max(p => p.PlayedAt) : (DateTimeOffset?)null;
        var watched = viewCount > 0;
        return new ImportState(key, watched, watched ? lastViewed : null, viewCount, watched ? lastViewed ?? lastPlay : lastPlay, offset, rating, Sorted(plays));
    }

    /// <summary>Only the history, without rating and position: the account cannot be read itself or its list lacks the item.</summary>
    private static ImportState? FromHistory(string key, List<ImportPlay> plays)
    {
        if (plays.Count == 0)
            return null;
        var last = plays.Max(p => p.PlayedAt);
        return new ImportState(key, true, last, plays.Count, last, 0, null, Sorted(plays));
    }

    private static List<ImportPlay> Sorted(List<ImportPlay> plays) =>
        [.. plays.OrderBy(p => p.PlayedAt).ThenBy(p => p.SourceKey, StringComparer.Ordinal)];

    private static bool ChangedSince(JsonElement entry, long since) =>
        PlexJson.Time(entry, "lastViewedAt")?.ToUnixTimeSeconds() > since || PlexJson.Time(entry, "lastRatedAt")?.ToUnixTimeSeconds() > since;

    /// <summary>The token of a full account: the connection's for the owner, else from the cache or anew from plex.tv.</summary>
    private async Task<string> AccountTokenAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        if (account.Key == PlexMapping.OwnerAccountKey)
            return connection.Token ?? string.Empty;
        if (cache.AccountTokens(connection)?.GetValueOrDefault(account.Key) is { } known)
            return known;
        var loaded = await LoadAccountTokensAsync(connection, cancellationToken).ConfigureAwait(false);
        return loaded.TryGetValue(account.Key, out var shared)
            ? shared.Token
            : throw new ImportSourceUnavailableException(ImportFailureReason.Unreachable, $"plex.tv has no server token for account {account.Key} any more.");
    }
}
