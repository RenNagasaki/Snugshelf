using System.Text.Json;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// The import source <c>plex</c> (IMPORT "Plex source", D34, D46, D48, D90 to D93). Endpoints only from IMPORT "Endpoints against
/// the specs": <c>GET /identity</c>, <c>GET /</c>, <c>GET /library/sections</c> (with <c>/{id}/prefs</c>, <c>/{id}/all</c>,
/// <c>/{id}/allLeaves</c>), <c>GET /library/metadata/{ids}</c>, <c>GET /accounts</c>, <c>GET /status/sessions</c>,
/// <c>GET /status/sessions/history/all</c>, plex.tv <c>GET /api/servers/{machineIdentifier}/shared_servers</c>.
/// State lives only in <see cref="PlexConnectionCache"/>, per connection and never per run. Every member ends within its
/// <see cref="PlexBudget"/>, and every returned value fits <see cref="ImportRules"/> (<see cref="PlexValues"/>).
/// </summary>
internal sealed partial class PlexSource(PlexClient client, PlexBudget budget, PlexConnectionCache cache, ILogger<PlexSource> logger) : IImportSource
{
    /// <summary>Entries per page (<c>X-Plex-Container-Size</c>).</summary>
    public int PageSize { get; init; } = 500;

    public Task<ImportSourceInfo> TestAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return budget.RunAsync(PlexCallKind.Connection, token => ReadInfoAsync(connection, token), cancellationToken);
    }

    public IAsyncEnumerable<ImportAccount> GetAccountsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return budget.EnumerateAsync(PlexCallKind.Connection, step => ReadAccountsAsync(connection, step), cancellationToken);
    }

    public IAsyncEnumerable<ImportItem> GetItemsAsync(ImportConnection connection, ImportLibrary library, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(library);
        return budget.EnumerateAsync(PlexCallKind.Job, step => ReadItemsAsync(connection, library, step), cancellationToken);
    }

    public IAsyncEnumerable<ImportState> GetStatesAsync(ImportConnection connection, ImportAccount account, ImportStateQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(query);
        return budget.EnumerateAsync(PlexCallKind.Job, step => ReadStatesAsync(connection, account, query, step), cancellationToken);
    }

    public Task<IReadOnlyList<ImportActivity>?> GetActiveSessionsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return budget.RunAsync(PlexCallKind.Connection, token => ReadSessionsAsync(connection, token), cancellationToken);
    }

    private async Task<ImportSourceInfo> ReadInfoAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var identity = await client.GetJsonAsync(connection.Url, connection.Token, "identity", cancellationToken).ConfigureAwait(false);
        var machine = MachineIdentifier(identity);
        var root = await client.GetJsonAsync(connection.Url, connection.Token, "", cancellationToken).ConfigureAwait(false);
        var libraries = await ReadLibrariesAsync(connection, connection.Token, cancellationToken).ConfigureAwait(false);
        return new ImportSourceInfo(machine, PlexValues.Title(PlexJson.Str(identity, "version")), PlexMapping.Platform(PlexJson.Str(root, "platform")), libraries);
    }

    private async IAsyncEnumerable<ImportAccount> ReadAccountsAsync(ImportConnection connection, PlexStep step)
    {
        var container = await client.GetJsonAsync(connection.Url, connection.Token, "accounts", step.Token).ConfigureAwait(false);
        var accounts = new List<(string Key, string? Name)>();
        var leftOut = 0;
        foreach (var entry in PlexJson.Array(container, "Account"))
        {
            var id = PlexJson.Str(entry, "id");
            if (string.IsNullOrEmpty(id) || id == "0")
                continue;
            if (PlexValues.AccountKey(id) is { } key)
                accounts.Add((key, PlexValues.Title(PlexJson.Str(entry, "name"))));
            else
                leftOut++;
        }
        if (leftOut > 0)
            LogAccountsLeftOut(logger, leftOut);

        var shared = await TryLoadAccountTokensAsync(connection, step).ConfigureAwait(false);
        foreach (var (key, name) in accounts)
        {
            if (key == PlexMapping.OwnerAccountKey)
            {
                yield return new ImportAccount(key, name ?? key, null, ImportAccountAccess.Full);
                continue;
            }
            var access = shared is null ? ImportAccountAccess.Unavailable
                : shared.ContainsKey(key) ? ImportAccountAccess.Full
                : ImportAccountAccess.HistoryOnly;
            var email = shared is not null && shared.TryGetValue(key, out var s) ? s.Email : null;
            yield return new ImportAccount(key, string.IsNullOrEmpty(name) ? key : name, email, access);
        }
    }

    private async IAsyncEnumerable<ImportItem> ReadItemsAsync(ImportConnection connection, ImportLibrary library, PlexStep step)
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        var leftOut = 0;
        if (library.Kind == ImportItemKinds.Show)
        {
            var prefs = await client.GetJsonAsync(connection.Url, connection.Token, $"library/sections/{Escape(library.Key)}/prefs", step.Token).ConfigureAwait(false);
            var libraryOrdering = PlexJson.Setting(PlexJson.Array(prefs, "Setting"), "showOrdering", fallbackToDefault: true);
            var shows = new Dictionary<string, (IReadOnlyDictionary<string, string> Ids, string? Ordering)>(StringComparer.Ordinal);
            await foreach (var entry in client.GetPagedAsync(connection.Url, connection.Token, ListingPath(library.Key, library.Kind), PageSize, step.Token).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") != "episode")
                    continue;
                if (ToItem(entry, library, ImportItemKinds.Episode) is not { } item)
                {
                    leftOut++;
                    continue;
                }
                var showKey = PlexJson.Str(entry, "grandparentRatingKey");
                (IReadOnlyDictionary<string, string> Ids, string? Ordering) show = (new Dictionary<string, string>(), libraryOrdering);
                if (!string.IsNullOrEmpty(showKey) && !shows.TryGetValue(showKey, out show))
                {
                    show = await ReadShowAsync(connection, showKey, libraryOrdering, step.Token).ConfigureAwait(false);
                    shows[showKey] = show;
                }
                index[PlexJson.Str(entry, "ratingKey")!] = item.Key;
                yield return PlexJson.Int(entry, "parentIndex") is { } season && PlexJson.Int(entry, "index") is { } episode
                    ? item with { Episode = new ImportEpisode(show.Ids, season, episode, PlexMapping.FileNumbering, PlexMapping.Ordering(show.Ordering)) }
                    : item;
            }
        }
        else
        {
            await foreach (var entry in client.GetPagedAsync(connection.Url, connection.Token, ListingPath(library.Key, library.Kind), PageSize, step.Token).ConfigureAwait(false))
            {
                if (PlexJson.Str(entry, "type") != "movie")
                    continue;
                if (ToItem(entry, library, ImportItemKinds.Movie) is not { } item)
                {
                    leftOut++;
                    continue;
                }
                index[PlexJson.Str(entry, "ratingKey")!] = item.Key;
                yield return item;
            }
        }
        cache.SetIndex(connection, library.Key, index);
        if (leftOut > 0)
            PlexValues.LogLeftOut(logger, leftOut);
    }

    private async Task<IReadOnlyList<ImportActivity>?> ReadSessionsAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var container = await client.GetJsonAsync(connection.Url, connection.Token, "status/sessions", cancellationToken).ConfigureAwait(false);
        var active = new List<ImportActivity>();
        foreach (var entry in PlexJson.Array(container, "Metadata"))
        {
            var user = PlexJson.Object(entry, "User") is { } u ? PlexValues.AccountKey(PlexJson.Str(u, "id")) : null;
            var section = PlexValues.LibraryKey(PlexJson.Str(entry, "librarySectionID"));
            if (user is null || section is null
                || PlexMapping.SourceItemKey(section, PlexJson.Str(entry, "guid"), PlexJson.Str(entry, "ratingKey")) is not { } key)
                continue;
            active.Add(new ImportActivity(user, key, PlexMapping.Ticks(PlexJson.Long(entry, "viewOffset"))));
        }
        return active;
    }

    private async Task<List<ImportLibrary>> ReadLibrariesAsync(ImportConnection connection, string? token, CancellationToken cancellationToken)
    {
        var container = await client.GetJsonAsync(connection.Url, token, "library/sections", cancellationToken).ConfigureAwait(false);
        var libraries = new List<ImportLibrary>();
        foreach (var directory in PlexJson.Array(container, "Directory"))
        {
            var kind = PlexJson.Str(directory, "type") switch
            {
                "movie" => ImportItemKinds.Movie,
                "show" => ImportItemKinds.Show,
                _ => null,
            };
            if (kind is not null && PlexJson.Str(directory, "key") is { } key)
                libraries.Add(new ImportLibrary(key, PlexJson.Str(directory, "title") ?? key, kind, PlexJson.Time(directory, "createdAt")));
        }
        return PlexValues.Libraries(libraries);
    }

    private async Task<(IReadOnlyDictionary<string, string> Ids, string? Ordering)> ReadShowAsync(
        ImportConnection connection, string showKey, string? libraryOrdering, CancellationToken cancellationToken)
    {
        var container = await client.GetJsonAsync(connection.Url, connection.Token, $"library/metadata/{Escape(showKey)}?includePreferences=1&includeGuids=1", cancellationToken).ConfigureAwait(false);
        var show = PlexJson.Array(container, "Metadata").FirstOrDefault();
        var ids = PlexMapping.ExternalIds(PlexJson.Str(show, "guid"), GuidIds(show));
        var preferences = PlexJson.Object(show, "Preferences") is { } p ? PlexJson.Array(p, "Setting") : [];
        var own = PlexJson.Setting(preferences, "showOrdering", fallbackToDefault: false);
        return (ids, string.IsNullOrEmpty(own) ? libraryOrdering : own);
    }

    private static ImportItem? ToItem(JsonElement entry, ImportLibrary library, string kind)
    {
        var ratingKey = PlexJson.Str(entry, "ratingKey");
        var guid = PlexJson.Str(entry, "guid");
        if (string.IsNullOrEmpty(ratingKey) || PlexMapping.SourceItemKey(library.Key, guid, ratingKey) is not { } key)
            return null;
        var path = PlexJson.Array(entry, "Media").SelectMany(m => PlexJson.Array(m, "Part")).Select(p => PlexJson.Str(p, "file")).FirstOrDefault(f => !string.IsNullOrEmpty(f));
        var addedAt = PlexJson.Time(entry, "addedAt");
        return new ImportItem(
            key,
            library.Key,
            kind,
            PlexMapping.ExternalIds(guid, GuidIds(entry)),
            null,
            PlexValues.Path(path),
            PlexValues.Title(PlexJson.Str(entry, "title")),
            PlexJson.Int(entry, "year"),
            addedAt,
            PlexMapping.AddedAtReliable(addedAt, library.CreatedAt));
    }

    private static IEnumerable<string> GuidIds(JsonElement entry) =>
        PlexJson.Array(entry, "Guid").Select(g => PlexJson.Str(g, "id")).OfType<string>();

    private static string ListingPath(string library, string kind) =>
        $"library/sections/{Escape(library)}/{(kind == ImportItemKinds.Show ? "allLeaves" : "all")}?includeGuids=1";

    /// <summary>Without plex.tv everyone but the owner is <see cref="ImportAccountAccess.Unavailable"/> and the run goes on (H-4).</summary>
    private async Task<Dictionary<string, (string Token, string? Email)>?> TryLoadAccountTokensAsync(ImportConnection connection, PlexStep step)
    {
        try
        {
            return await step.RunPlexTvAsync(token => LoadAccountTokensAsync(connection, token)).ConfigureAwait(false);
        }
        catch (ImportSourceUnavailableException e)
        {
            cache.ClearAccountTokens(connection);
            LogPlexTvUnavailable(logger, connection.Url.Authority, "import.source_" + e.Code);
            return null;
        }
    }

    private async Task<Dictionary<string, (string Token, string? Email)>> LoadAccountTokensAsync(ImportConnection connection, CancellationToken cancellationToken)
    {
        var identity = await client.GetJsonAsync(connection.Url, connection.Token, "identity", cancellationToken).ConfigureAwait(false);
        var machine = MachineIdentifier(identity);
        var shared = await client.GetSharedServersAsync(connection.Token ?? string.Empty, machine, cancellationToken).ConfigureAwait(false);
        cache.SetAccountTokens(connection, shared.ToDictionary(p => p.Key, p => p.Value.Token, StringComparer.Ordinal));
        return shared;
    }

    private static string MachineIdentifier(JsonElement identity) =>
        PlexValues.InstanceKey(PlexJson.Str(identity, "machineIdentifier")) ?? throw PlexClient.BadResponse("The server sent no usable machineIdentifier.");

    private static string Escape(string value) => Uri.EscapeDataString(value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "plex.tv did not give the server tokens for {Server} ({Code}), accounts other than the owner are unavailable")]
    private static partial void LogPlexTvUnavailable(ILogger logger, string server, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} accounts of a Plex server were left out, because their key cannot be stored")]
    private static partial void LogAccountsLeftOut(ILogger logger, int count);
}
