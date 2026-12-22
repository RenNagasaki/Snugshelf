using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Core.Import;
using Snugshelf.Core.Libraries;
using static Snugshelf.Import.Registries.ImportSourceMapping;
using ContractKinds = Snugshelf.Addons.Abstractions.Imports.ImportItemKinds;

namespace Snugshelf.Import.Plex;

/// <summary>
/// Quelle Plex (IMPORT „Plex-Quelle“, D34, D46, D48, D90 bis D93). Endpunkte nur aus IMPORT „Endpunkte gegen die Specs“:
/// <c>GET /identity</c>, <c>GET /</c>, <c>GET /library/sections</c> (+ <c>/{id}/prefs</c>, <c>/{id}/all</c>,
/// <c>/{id}/allLeaves</c>), <c>GET /library/metadata/{ids}</c>, <c>GET /accounts</c>, <c>GET /status/sessions</c>,
/// <c>GET /status/sessions/history/all</c>, plex.tv <c>GET /api/servers/{machineIdentifier}/shared_servers</c>.
/// Zustand nur in <see cref="PlexConnectionCache"/> (je Verbindung, nie je Lauf am Handler).
/// </summary>
public sealed partial class PlexSource(IHttpClientFactory clients, PlexConnectionCache cache, ILogger<PlexSource> logger, PlexRetryPolicy? retry = null) : IImportSource
{
    public const string Type = "plex";

    /// <summary>Name des <see cref="HttpClient"/> (Tests ersetzen seinen Handler).</summary>
    public const string HttpClientName = "snugshelf-plex";

    /// <summary>Höchstzahl der IDs je <c>GET /library/metadata/{ids}</c>.</summary>
    private const int MetadataBatch = 50;

    private readonly PlexClient _client = new(clients, retry);

    /// <summary>Einträge je Seite (<c>X-Plex-Container-Size</c>).</summary>
    public int PageSize { get; init; } = 500;

    public async Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var identity = await _client.GetJsonAsync(connection.Url, connection.Token, "identity", cancellationToken).ConfigureAwait(false);
        var machine = PlexJson.Str(identity, "machineIdentifier");
        if (string.IsNullOrEmpty(machine))
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "The server sent no machineIdentifier.");
        var root = await _client.GetJsonAsync(connection.Url, connection.Token, "", cancellationToken).ConfigureAwait(false);
        var libraries = await GetLibrariesAsync(connection, connection.Token, cancellationToken).ConfigureAwait(false);
        return new ImportSourceInfo(machine, PlexJson.Str(identity, "version"), ToContractPlatform(PlexMapping.Platform(PlexJson.Str(root, "platform"))), libraries);
    }

    public async IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var container = await _client.GetJsonAsync(connection.Url, connection.Token, "accounts", cancellationToken).ConfigureAwait(false);
        var accounts = PlexJson.Array(container, "Account")
            .Select(a => (Key: PlexJson.Str(a, "id"), Name: PlexJson.Str(a, "name")))
            .Where(a => !string.IsNullOrEmpty(a.Key) && a.Key != "0")
            .ToList();

        var shared = await TryLoadAccountTokensAsync(connection, cancellationToken).ConfigureAwait(false);
        foreach (var (key, name) in accounts)
        {
            if (key == PlexMapping.OwnerAccountKey)
            {
                yield return new ImportAccount(key!, name ?? key!, null, ImportAccountAccess.Full);
                continue;
            }
            var access = shared is null ? ImportAccountAccess.Unavailable
                : shared.ContainsKey(key!) ? ImportAccountAccess.Full
                : ImportAccountAccess.HistoryOnly;
            var email = shared is not null && shared.TryGetValue(key!, out var s) ? s.Email : null;
            yield return new ImportAccount(key!, string.IsNullOrEmpty(name) ? key! : name, email, access);
        }
    }

    public async IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(library);
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        if (library.Kind == ContractKinds.Show)
        {
            var prefs = await _client.GetJsonAsync(connection.Url, connection.Token, $"library/sections/{Escape(library.Key)}/prefs", cancellationToken).ConfigureAwait(false);
            var libraryOrdering = PlexJson.Setting(PlexJson.Array(prefs, "Setting"), "showOrdering", fallbackToDefault: true);
            var shows = new Dictionary<string, (IReadOnlyDictionary<string, string> Ids, string? Ordering)>(StringComparer.Ordinal);
            await foreach (var entry in _client.GetPagedAsync(connection.Url, connection.Token, $"library/sections/{Escape(library.Key)}/allLeaves?includeGuids=1", PageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") != "episode" || ToItem(entry, library, ContractKinds.Episode) is not { } item)
                    continue;
                var showKey = PlexJson.Str(entry, "grandparentRatingKey");
                (IReadOnlyDictionary<string, string> Ids, string? Ordering) show = (new Dictionary<string, string>(), libraryOrdering);
                if (!string.IsNullOrEmpty(showKey) && !shows.TryGetValue(showKey, out show))
                {
                    show = await GetShowAsync(connection, showKey, libraryOrdering, cancellationToken).ConfigureAwait(false);
                    shows[showKey] = show;
                }
                var season = PlexJson.Long(entry, "parentIndex");
                var episode = PlexJson.Long(entry, "index");
                var withEpisode = season is { } s && episode is { } e
                    ? item with { Episode = new ImportEpisode(show.Ids, (int)s, (int)e, EpisodeOrderingRules.File, PlexMapping.Ordering(show.Ordering)) }
                    : item;
                index[PlexJson.Str(entry, "ratingKey")!] = item.Key;
                yield return withEpisode;
            }
        }
        else
        {
            await foreach (var entry in _client.GetPagedAsync(connection.Url, connection.Token, $"library/sections/{Escape(library.Key)}/all?includeGuids=1", PageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") != "movie" || ToItem(entry, library, ContractKinds.Movie) is not { } item)
                    continue;
                index[PlexJson.Str(entry, "ratingKey")!] = item.Key;
                yield return item;
            }
        }
        cache.SetIndex(ToCore(connection), library.Key, index);
    }

    public async IAsyncEnumerable<ImportState> GetStatesAsync(
        ImportConnection connection, ImportAccount account, ImportStateQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(query);
        var libraries = query.LibraryKeys.ToHashSet(StringComparer.Ordinal);
        if (libraries.Count == 0)
            yield break;
        var wanted = query.SourceItemKeys?.ToHashSet(StringComparer.Ordinal);
        var since = query.Since is { } t ? t.ToUnixTimeSeconds() : (long?)null;

        // Abbildung ratingKey → SourceItemKey: aus dem Cache der Verbindung oder selbst geladen (R-H1), nie still leer.
        var sections = await GetSectionKindsAsync(connection, cancellationToken).ConfigureAwait(false);
        var indexes = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var library in libraries)
            indexes[library] = cache.Index(ToCore(connection), library) ?? await LoadIndexAsync(connection, library, sections, cancellationToken).ConfigureAwait(false);

        var plays = await ReadPlaysAsync(connection, account, libraries, wanted, indexes, sections, since, query.Counters, cancellationToken).ConfigureAwait(false);

        var listing = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (account.Access == ImportAccountAccess.Full)
        {
            var token = await AccountTokenAsync(connection, account, cancellationToken).ConfigureAwait(false);
            var visible = account.Key == PlexMapping.OwnerAccountKey
                ? libraries
                : (await GetLibrariesAsync(connection, token, cancellationToken).ConfigureAwait(false)).Select(l => l.Key).Where(libraries.Contains).ToHashSet(StringComparer.Ordinal);
            await foreach (var (key, entry) in ReadListingAsync(connection, token, visible, wanted, indexes, sections, cancellationToken).ConfigureAwait(false))
                listing[key] = entry;
        }

        foreach (var key in listing.Keys.Union(plays.Keys).Order(StringComparer.Ordinal))
        {
            if (wanted is not null && !wanted.Contains(key))
                continue;
            var itemPlays = plays.GetValueOrDefault(key) ?? [];
            var state = listing.TryGetValue(key, out var entry) ? FromListing(key, entry, itemPlays) : FromHistory(key, itemPlays);
            if (state is null)
                continue;
            if (since is { } from && itemPlays.Count == 0 && !ChangedSince(entry, from, listing.ContainsKey(key)))
                continue;
            yield return state;
        }
    }

    public async Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var container = await _client.GetJsonAsync(connection.Url, connection.Token, "status/sessions", cancellationToken).ConfigureAwait(false);
        var active = new List<ImportActivity>();
        foreach (var entry in PlexJson.Array(container, "Metadata"))
        {
            var user = PlexJson.Object(entry, "User") is { } u ? PlexJson.Str(u, "id") : null;
            var section = PlexJson.Str(entry, "librarySectionID");
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(section)
                || PlexMapping.SourceItemKey(section, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is not { } key)
                continue;
            active.Add(new ImportActivity(user, key, PlexMapping.Ticks(PlexJson.Long(entry, "viewOffset"))));
        }
        return active;
    }

    private async Task<List<ImportLibrary>> GetLibrariesAsync(ImportConnection connection, string? token, CancellationToken cancellationToken)
    {
        var container = await _client.GetJsonAsync(connection.Url, token, "library/sections", cancellationToken).ConfigureAwait(false);
        var libraries = new List<ImportLibrary>();
        foreach (var directory in PlexJson.Array(container, "Directory"))
        {
            var kind = PlexJson.Str(directory, "type") switch
            {
                "movie" => ContractKinds.Movie,
                "show" => ContractKinds.Show,
                _ => (string?)null,
            };
            var key = PlexJson.Str(directory, "key");
            if (kind is null || string.IsNullOrEmpty(key))
                continue;
            libraries.Add(new ImportLibrary(key, PlexJson.Str(directory, "title") ?? key, kind, PlexJson.Time(directory, "createdAt")));
        }
        return libraries;
    }

    private async Task<Dictionary<string, string>> GetSectionKindsAsync(ImportConnection connection, CancellationToken cancellationToken) =>
        (await GetLibrariesAsync(connection, connection.Token, cancellationToken).ConfigureAwait(false)).ToDictionary(l => l.Key, l => l.Kind, StringComparer.Ordinal);

    private async Task<(IReadOnlyDictionary<string, string> Ids, string? Ordering)> GetShowAsync(
        ImportConnection connection, string showKey, string? libraryOrdering, CancellationToken cancellationToken)
    {
        var container = await _client.GetJsonAsync(connection.Url, connection.Token, $"library/metadata/{Escape(showKey)}?includePreferences=1&includeGuids=1", cancellationToken).ConfigureAwait(false);
        var show = PlexJson.Array(container, "Metadata").FirstOrDefault();
        var ids = PlexMapping.ExternalIds(PlexJson.Str(show, "guid"), GuidIds(show));
        var preferences = PlexJson.Object(show, "Preferences") is { } p ? PlexJson.Array(p, "Setting") : [];
        var own = PlexJson.Setting(preferences, "showOrdering", fallbackToDefault: false);
        return (ids, string.IsNullOrEmpty(own) ? libraryOrdering : own);
    }

    /// <summary>Abbildung einer Bibliothek selbst laden (Owner-Liste), wenn der Cache sie nicht hat oder sie veraltet ist.</summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadIndexAsync(
        ImportConnection connection, string library, Dictionary<string, string> sections, CancellationToken cancellationToken)
    {
        if (!sections.TryGetValue(library, out var kind))
            throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"The server has no library {library}.");
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        await foreach (var entry in _client.GetPagedAsync(connection.Url, connection.Token, ListingPath(library, kind), PageSize, cancellationToken).ConfigureAwait(false))
        {
            var ratingKey = PlexJson.Str(entry, "ratingKey");
            if (!string.IsNullOrEmpty(ratingKey) && PlexMapping.SourceItemKey(library, PlexJson.Str(entry, "guid"), ratingKey) is { } key)
                index[ratingKey] = key;
        }
        cache.SetIndex(ToCore(connection), library, index);
        return index;
    }

    private static string ListingPath(string library, string kind) =>
        kind == ContractKinds.Show ? $"library/sections/{Escape(library)}/allLeaves?includeGuids=1" : $"library/sections/{Escape(library)}/all?includeGuids=1";

    /// <summary>
    /// Wiedergaben des Accounts über den Owner (<c>history/all</c>, nur <c>viewType</c> 0), je <c>SourceItemKey</c>. Ohne
    /// <c>ratingKey</c> → <see cref="ImportReadCounters.AddPlaysWithoutSourceItem"/>, nicht abbildbar →
    /// <see cref="ImportReadCounters.AddSkippedEntries"/>.
    /// </summary>
    private async Task<Dictionary<string, List<ImportPlay>>> ReadPlaysAsync(
        ImportConnection connection, ImportAccount account, HashSet<string> libraries, HashSet<string>? wanted,
        Dictionary<string, IReadOnlyDictionary<string, string>> indexes, Dictionary<string, string> sections, long? since,
        ImportReadCounters? counters, CancellationToken cancellationToken)
    {
        var filter = "accountID=" + Uri.EscapeDataString(account.Key) + (since is { } s ? "&viewedAt%3E=" + s.ToString(CultureInfo.InvariantCulture) : "");
        var requests = new List<string>();
        if (wanted is null)
            requests.Add("status/sessions/history/all?" + filter);
        else
        {
            foreach (var ratingKey in RatingKeysOf(wanted, indexes))
                requests.Add("status/sessions/history/all?" + filter + "&metadataItemID=" + Uri.EscapeDataString(ratingKey));
        }

        var plays = new Dictionary<string, List<ImportPlay>>(StringComparer.Ordinal);
        var reloaded = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            await foreach (var entry in _client.GetPagedAsync(connection.Url, connection.Token, request, PageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Long(entry, "viewType") is { } viewType && viewType != 0)
                    continue;
                if (PlexJson.Str(entry, "accountID") is { } id && id != account.Key)
                    continue;
                var section = PlexJson.Str(entry, "librarySectionID");
                if (section is null || !libraries.Contains(section))
                    continue;
                var ratingKey = PlexJson.Str(entry, "ratingKey");
                if (string.IsNullOrEmpty(ratingKey))
                {
                    counters?.AddPlaysWithoutSourceItem();
                    continue;
                }
                if (!indexes[section].TryGetValue(ratingKey, out var key) && reloaded.Add(section))
                {
                    // Veraltete Abbildung (neues Item, Plex-Fix-Match): einmal je Bibliothek und Aufruf neu laden.
                    indexes[section] = await LoadIndexAsync(connection, section, sections, cancellationToken).ConfigureAwait(false);
                    indexes[section].TryGetValue(ratingKey, out key);
                }
                var viewedAt = PlexJson.Long(entry, "viewedAt");
                var sourceKey = viewedAt is { } v ? PlexMapping.SourceKey(PlexJson.Str(entry, "historyKey"), v) : null;
                if (key is null || sourceKey is null)
                {
                    counters?.AddSkippedEntries();
                    continue;
                }
                if (since is { } from && viewedAt <= from)
                    continue;
                if (!plays.TryGetValue(key, out var list))
                    plays[key] = list = [];
                list.Add(new ImportPlay(sourceKey, DateTimeOffset.FromUnixTimeSeconds(viewedAt!.Value)));
            }
        }
        return plays;
    }

    private static IEnumerable<string> RatingKeysOf(HashSet<string> wanted, Dictionary<string, IReadOnlyDictionary<string, string>> indexes) =>
        indexes.Values.SelectMany(i => i).Where(p => wanted.Contains(p.Value)).Select(p => p.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    /// <summary>Zustandsfelder aus der Bibliotheksliste mit dem Token des Accounts (eigener Zustand).</summary>
    private async IAsyncEnumerable<(string Key, JsonElement Entry)> ReadListingAsync(
        ImportConnection connection, string token, HashSet<string> libraries, HashSet<string>? wanted,
        Dictionary<string, IReadOnlyDictionary<string, string>> indexes, Dictionary<string, string> sections,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (wanted is not null)
        {
            var ratingKeys = indexes.Where(i => libraries.Contains(i.Key))
                .SelectMany(i => i.Value).Where(p => wanted.Contains(p.Value)).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
            foreach (var batch in ratingKeys.Chunk(MetadataBatch))
            {
                var path = "library/metadata/" + string.Join(",", batch.Select(Escape)) + "?includeGuids=1";
                var container = await _client.GetJsonAsync(connection.Url, token, path, cancellationToken).ConfigureAwait(false);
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
            if (!sections.TryGetValue(library, out var kind))
                continue;
            var type = kind == ContractKinds.Show ? "episode" : "movie";
            await foreach (var entry in _client.GetPagedAsync(connection.Url, token, ListingPath(library, kind), PageSize, cancellationToken).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") == type && PlexMapping.SourceItemKey(library, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is { } key)
                    yield return (key, entry);
            }
        }
    }

    /// <summary>
    /// IMPORT „Was <c>viewCount</c> und die History zählen“: <c>PlayCount = viewCount</c>, <c>WatchedAt = LastPlayedAt =
    /// lastViewedAt</c> nur bei <c>viewCount &gt; 0</c>, sonst <c>LastPlayedAt</c> = Maximum der Plays. Ohne Zustand und Plays: nichts.
    /// </summary>
    private static ImportState? FromListing(string key, JsonElement entry, List<ImportPlay> plays)
    {
        var viewCount = (int)Math.Max(0, PlexJson.Long(entry, "viewCount") ?? 0);
        var offset = PlexMapping.Ticks(PlexJson.Long(entry, "viewOffset"));
        var rating = PlexMapping.Rating(PlexJson.Double(entry, "userRating"));
        if (viewCount == 0 && offset == 0 && rating is null && plays.Count == 0)
            return null;
        var lastViewed = PlexJson.Time(entry, "lastViewedAt");
        var lastPlay = plays.Count > 0 ? plays.Max(p => p.PlayedAt) : (DateTimeOffset?)null;
        var watched = viewCount > 0;
        return new ImportState(key, watched, watched ? lastViewed : null, viewCount, watched ? lastViewed ?? lastPlay : lastPlay, offset, rating, Sorted(plays));
    }

    /// <summary><c>HistoryOnly</c>/<c>Unavailable</c> (oder Item nicht in der eigenen Liste): nur die History, kein Rating, keine Position.</summary>
    private static ImportState? FromHistory(string key, List<ImportPlay> plays)
    {
        if (plays.Count == 0)
            return null;
        var last = plays.Max(p => p.PlayedAt);
        return new ImportState(key, true, last, plays.Count, last, 0, null, Sorted(plays));
    }

    private static List<ImportPlay> Sorted(List<ImportPlay> plays) =>
        [.. plays.OrderBy(p => p.PlayedAt).ThenBy(p => p.SourceKey, StringComparer.Ordinal)];

    private static bool ChangedSince(JsonElement entry, long since, bool hasEntry) =>
        hasEntry && ((PlexJson.Long(entry, "lastViewedAt") ?? 0) > since || (PlexJson.Long(entry, "lastRatedAt") ?? 0) > since);

    private ImportItem? ToItem(JsonElement entry, ImportLibrary library, string kind)
    {
        var ratingKey = PlexJson.Str(entry, "ratingKey");
        var guid = PlexJson.Str(entry, "guid");
        if (string.IsNullOrEmpty(ratingKey) || PlexMapping.SourceItemKey(library.Key, guid, ratingKey) is not { } key)
            return null;
        var path = PlexJson.Array(entry, "Media").SelectMany(m => PlexJson.Array(m, "Part")).Select(p => PlexJson.Str(p, "file")).FirstOrDefault(f => !string.IsNullOrEmpty(f));
        var addedAt = PlexJson.Time(entry, "addedAt");
        var year = PlexJson.Long(entry, "year");
        return new ImportItem(
            key,
            library.Key,
            kind,
            PlexMapping.ExternalIds(guid, GuidIds(entry)),
            null,
            path,
            PlexJson.Str(entry, "title"),
            year is { } y ? (int)y : null,
            addedAt,
            PlexMapping.AddedAtReliable(addedAt, library.CreatedAt));
    }

    private static IEnumerable<string> GuidIds(JsonElement entry) =>
        PlexJson.Array(entry, "Guid").Select(g => PlexJson.Str(g, "id")).OfType<string>();

    /// <summary>Token eines vollen Accounts: Owner = Verbindung, sonst Cache der Verbindung, bei Bedarf neu von plex.tv.</summary>
    private async Task<string> AccountTokenAsync(ImportConnection connection, ImportAccount account, CancellationToken cancellationToken)
    {
        if (account.Key == PlexMapping.OwnerAccountKey)
            return connection.Token ?? string.Empty;
        var tokens = cache.AccountTokens(ToCore(connection));
        if (tokens is null || !tokens.ContainsKey(account.Key))
        {
            var loaded = await LoadAccountTokensAsync(connection, cancellationToken).ConfigureAwait(false);
            tokens = loaded.ToDictionary(p => p.Key, p => p.Value.Token, StringComparer.Ordinal);
        }
        return tokens.TryGetValue(account.Key, out var token)
            ? token
            : throw new SourceUnavailableException(ImportErrors.SourceUnreachable, $"plex.tv has no server token for account {account.Key} any more.");
    }

    private async Task<Dictionary<string, (string Token, string? Email)>?> TryLoadAccountTokensAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            return await LoadAccountTokensAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceUnavailableException e)
        {
            // H-4: plex.tv aus → alle außer dem Owner Unavailable, der Lauf geht weiter.
            cache.ClearAccountTokens(ToCore(connection));
            LogPlexTvUnavailable(logger, connection.Url.Authority, e.Code);
            return null;
        }
    }

    private async Task<Dictionary<string, (string Token, string? Email)>> LoadAccountTokensAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var identity = await _client.GetJsonAsync(connection.Url, connection.Token, "identity", cancellationToken).ConfigureAwait(false);
        var machine = PlexJson.Str(identity, "machineIdentifier")
            ?? throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "The server sent no machineIdentifier.");
        var shared = await _client.GetSharedServersAsync(connection.Token ?? string.Empty, machine, cancellationToken).ConfigureAwait(false);
        cache.SetAccountTokens(ToCore(connection), shared.ToDictionary(p => p.Key, p => p.Value.Token, StringComparer.Ordinal));
        return shared;
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "plex.tv did not give the server tokens for {Server} ({Code}), accounts other than the owner are unavailable")]
    private static partial void LogPlexTvUnavailable(ILogger logger, string server, string code);
}
