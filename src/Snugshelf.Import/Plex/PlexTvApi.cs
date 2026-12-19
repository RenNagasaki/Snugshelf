using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Plex;

/// <summary>A plex.tv user as the owner sees it: numeric id (= account key on the server), uuid (community API), title, picture.</summary>
internal sealed record PlexUserProfile(string Id, string? Uuid, string Title, Uri? Thumb);

/// <summary>
/// plex.tv, discover, metadata and community calls (IMPORT "Unofficial Plex endpoints", research 2026-12-12). Users:
/// <c>api/v2/user</c> (the owner, account key <c>1</c> on the server), <c>api/v2/friends</c>, <c>api/home/users</c> (XML).
/// Watchlists: own via <c>discover.provider.plex.tv/library/sections/watchlist/all</c> (paged), friends via the
/// <c>community.plex.tv/api</c> GraphQL query <c>GetWatchlistHub</c> with the owner token and the friend's uuid; GUIDs of an
/// entry via <c>metadata.provider.plex.tv/library/metadata/{id}?includeGuids=1</c> (cached in <see cref="PlexGuidCache"/>).
/// </summary>
internal sealed class PlexTvApi(PlexClient client, PlexGuidCache guids)
{
    public const int WatchlistPageSize = 100;

    private const string WatchlistQuery =
        "query GetWatchlistHub($uuid: ID = \"\", $first: PaginationInt!, $after: String) { user(id: $uuid) { watchlist(first: $first, after: $after) { nodes { ... on MetadataItem { id title type } } pageInfo { hasNextPage endCursor } } } }";

    public async Task<JsonElement> GetPlexTvAsync(string token, string relative, string? clientIdentifier, CancellationToken cancellationToken)
    {
        var call = new PlexCall(HttpMethod.Get, PlexClient.PlexTv, relative, token, ClientIdentifier: clientIdentifier);
        var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            throw PlexClient.Failure(call, answer.Status);
        return PlexClient.Root(answer.Body, relative);
    }

    /// <summary>Owner (key <c>1</c>), friends and home users of the owner token, by account key.</summary>
    public async Task<Dictionary<string, PlexUserProfile>> GetUsersAsync(string ownerToken, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, PlexUserProfile>(StringComparer.Ordinal);
        var owner = await GetPlexTvAsync(ownerToken, "api/v2/user", null, cancellationToken).ConfigureAwait(false);
        if (Profile(owner) is { } me)
            result[PlexMapping.OwnerAccountKey] = me;

        var friends = await GetPlexTvAsync(ownerToken, "api/v2/friends", null, cancellationToken).ConfigureAwait(false);
        if (friends.ValueKind == JsonValueKind.Array)
        {
            foreach (var friend in friends.EnumerateArray())
            {
                if (Profile(friend) is { } profile)
                    result.TryAdd(profile.Id, profile);
            }
        }

        var homeCall = new PlexCall(HttpMethod.Get, PlexClient.PlexTv, "api/home/users", ownerToken, "application/xml");
        var home = await client.SendAsync(homeCall, cancellationToken).ConfigureAwait(false);
        if (home.IsSuccess)
        {
            try
            {
                foreach (var user in XDocument.Parse(home.Body).Descendants("User"))
                {
                    var id = (string?)user.Attribute("id");
                    if (string.IsNullOrEmpty(id) || result.ContainsKey(id))
                        continue;
                    result[id] = new PlexUserProfile(id, (string?)user.Attribute("uuid"), FirstText((string?)user.Attribute("title"), (string?)user.Attribute("username")) ?? id,
                        ThumbOf((string?)user.Attribute("thumb")));
                }
            }
            catch (System.Xml.XmlException)
            {
                // Plex Home is optional; an unreadable list only means no home users.
            }
        }
        return result;
    }

    private static PlexUserProfile? Profile(JsonElement e)
    {
        var id = PlexJson.Str(e, "id");
        if (string.IsNullOrEmpty(id))
            return null;
        return new PlexUserProfile(id, PlexJson.Str(e, "uuid"), FirstText(PlexJson.Str(e, "title"), PlexJson.Str(e, "username")) ?? id, ThumbOf(PlexJson.Str(e, "thumb")));
    }

    /// <summary>Own watchlist through discover (any token of a plex.tv account).</summary>
    public async Task<WatchlistRead> ReadOwnWatchlistAsync(string token, string? clientIdentifier, CancellationToken cancellationToken)
    {
        var entries = new List<WatchlistEntry>();
        var start = 0;
        while (true)
        {
            var call = new PlexCall(HttpMethod.Get, PlexClient.Discover, "library/sections/watchlist/all", token, ClientIdentifier: clientIdentifier,
                Start: start, Size: WatchlistPageSize);
            var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
            if (answer.Status is HttpStatusCode.NotFound)
                return WatchlistRead.Hidden;
            if (!answer.IsSuccess)
                throw PlexClient.Failure(call, answer.Status);
            var container = PlexClient.Container(answer.Body, call.Relative);
            var count = 0;
            foreach (var entry in PlexJson.Array(container, "Metadata"))
            {
                count++;
                var id = PlexJson.Str(entry, "ratingKey");
                if (string.IsNullOrEmpty(id))
                    continue;
                var addedAt = PlexJson.Time(entry, "watchlistedAt");
                if (await ResolveAsync(token, id, PlexJson.Str(entry, "type"), PlexJson.Str(entry, "title"), clientIdentifier, cancellationToken).ConfigureAwait(false) is { } resolved)
                    entries.Add(resolved with { AddedAt = addedAt });
            }
            start += count;
            var total = PlexJson.Long(container, "totalSize");
            if (count < WatchlistPageSize || (total is { } t && start >= t))
                return new WatchlistRead(entries, false);
        }
    }

    /// <summary>
    /// A friend's watchlist through the community GraphQL query with the owner token. 403/404, GraphQL errors or no user
    /// mean the friend's privacy setting hides it (<see cref="WatchlistRead.Hidden"/>).
    /// </summary>
    public async Task<WatchlistRead> ReadFriendWatchlistAsync(string ownerToken, string uuid, CancellationToken cancellationToken)
    {
        var entries = new List<WatchlistEntry>();
        string? after = null;
        while (true)
        {
            var variables = new JsonObject { ["uuid"] = uuid, ["first"] = WatchlistPageSize };
            if (after is not null)
                variables["after"] = after;
            var body = new JsonObject { ["query"] = WatchlistQuery, ["variables"] = variables }.ToJsonString();
            var call = new PlexCall(HttpMethod.Post, PlexClient.Community, "api", ownerToken, JsonBody: body);
            var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
            if (answer.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                return WatchlistRead.Hidden;
            if (!answer.IsSuccess)
                throw PlexClient.Failure(call, answer.Status);
            var root = PlexClient.Root(answer.Body, call.Relative);
            if (root.ValueKind != JsonValueKind.Object)
                throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "community.plex.tv sent no GraphQL answer.");
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
                return WatchlistRead.Hidden;
            var watchlist = PlexJson.Object(root, "data") is { } data && PlexJson.Object(data, "user") is { } user ? PlexJson.Object(user, "watchlist") : null;
            if (watchlist is not { } list)
                return WatchlistRead.Hidden;
            foreach (var node in PlexJson.Array(list, "nodes"))
            {
                var id = PlexJson.Str(node, "id");
                if (!string.IsNullOrEmpty(id)
                    && await ResolveAsync(ownerToken, id, PlexJson.Str(node, "type"), PlexJson.Str(node, "title"), null, cancellationToken).ConfigureAwait(false) is { } resolved)
                    entries.Add(resolved);
            }
            var page = PlexJson.Object(list, "pageInfo");
            var next = page is { } p && p.TryGetProperty("hasNextPage", out var more) && more.ValueKind == JsonValueKind.True ? PlexJson.Str(p, "endCursor") : null;
            if (string.IsNullOrEmpty(next) || next == after)
                return new WatchlistRead(entries, false);
            after = next;
        }
    }

    /// <summary>Kind and GUIDs of a Plex metadata id; <c>null</c> for anything but a movie or a show.</summary>
    private async Task<WatchlistEntry?> ResolveAsync(string token, string id, string? type, string? title, string? clientIdentifier, CancellationToken cancellationToken)
    {
        if (guids.TryGet(id) is not { } resolved)
        {
            var relative = "library/metadata/" + Uri.EscapeDataString(id) + "?includeGuids=1";
            var call = new PlexCall(HttpMethod.Get, PlexClient.MetadataProvider, relative, token, ClientIdentifier: clientIdentifier);
            var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
            if (answer.IsSuccess)
            {
                var metadata = PlexJson.Array(PlexClient.Container(answer.Body, relative), "Metadata").FirstOrDefault();
                resolved = new PlexGuidCache.Entry(
                    PlexJson.Str(metadata, "type") ?? type,
                    PlexJson.Str(metadata, "title") ?? title,
                    PlexJson.Long(metadata, "year") is { } y ? (int)y : null,
                    AllIds(PlexJson.Array(metadata, "Guid").Select(g => PlexJson.Str(g, "id")).OfType<string>()));
            }
            else if (answer.Status == HttpStatusCode.NotFound)
            {
                resolved = new PlexGuidCache.Entry(type, title, null, []);
            }
            else
            {
                throw PlexClient.Failure(call, answer.Status);
            }
            guids.Set(id, resolved);
        }
        var kind = (resolved.Type ?? type)?.ToLowerInvariant() switch
        {
            "movie" => DiscoverKind.Movie,
            "show" => DiscoverKind.Show,
            _ => (DiscoverKind?)null,
        };
        var name = FirstText(resolved.Title, title);
        return kind is null || name is null ? null : new WatchlistEntry(kind.Value, name, resolved.Year, resolved.Ids, null);
    }

    /// <summary>Every <c>tmdb://</c>, <c>tvdb://</c>, <c>imdb://</c> value, duplicates removed (a title may carry several TVDB ids).</summary>
    internal static IReadOnlyList<WatchlistExternalId> AllIds(IEnumerable<string> guidIds)
    {
        var ids = new List<WatchlistExternalId>();
        foreach (var id in guidIds)
        {
            var separator = id.IndexOf("://", StringComparison.Ordinal);
            if (separator <= 0)
                continue;
            var provider = id[..separator];
            var value = id[(separator + 3)..].Split('?')[0];
            if (provider is "imdb" or "tmdb" or "tvdb" && value.Length > 0 && !ids.Contains(new WatchlistExternalId(provider, value)))
                ids.Add(new WatchlistExternalId(provider, value));
        }
        return ids;
    }

    /// <summary><c>POST api/v2/pins?strong=true</c>: a PIN the user confirms on <c>app.plex.tv/auth</c>.</summary>
    public async Task<(string Id, string Code, DateTimeOffset ExpiresAt)> CreatePinAsync(string clientIdentifier, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var call = new PlexCall(HttpMethod.Post, PlexClient.PlexTv, "api/v2/pins?strong=true", null, ClientIdentifier: clientIdentifier);
        var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            throw PlexClient.Failure(call, answer.Status);
        var root = PlexClient.Root(answer.Body, call.Relative);
        var id = PlexJson.Str(root, "id");
        var code = PlexJson.Str(root, "code");
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(code))
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "plex.tv sent no PIN.");
        return (id, code, ParseTime(PlexJson.Str(root, "expiresAt")) ?? now.AddMinutes(15));
    }

    /// <summary><c>GET api/v2/pins/{id}</c>: token once confirmed; 404 or past <c>expiresAt</c> = expired.</summary>
    public async Task<SelfImport.SelfImportPinCheck> CheckPinAsync(string clientIdentifier, string pinId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var call = new PlexCall(HttpMethod.Get, PlexClient.PlexTv, "api/v2/pins/" + Uri.EscapeDataString(pinId), null, ClientIdentifier: clientIdentifier);
        var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (answer.Status == HttpStatusCode.NotFound)
            return new(null, true);
        if (!answer.IsSuccess)
            throw PlexClient.Failure(call, answer.Status);
        var root = PlexClient.Root(answer.Body, call.Relative);
        var token = PlexJson.Str(root, "authToken");
        if (!string.IsNullOrEmpty(token))
            return new(token, false);
        return new(null, ParseTime(PlexJson.Str(root, "expiresAt")) is { } expires && expires <= now);
    }

    /// <summary><c>GET api/v2/resources?includeHttps=1</c>: the servers of the user (provides <c>server</c>).</summary>
    public async Task<IReadOnlyList<SelfImport.SelfImportServer>> GetServersAsync(string token, string clientIdentifier, CancellationToken cancellationToken)
    {
        var root = await GetPlexTvAsync(token, "api/v2/resources?includeHttps=1", clientIdentifier, cancellationToken).ConfigureAwait(false);
        var servers = new List<SelfImport.SelfImportServer>();
        if (root.ValueKind != JsonValueKind.Array)
            throw new SourceUnavailableException(ImportErrors.SourceBadResponse, "plex.tv sent no resource list.");
        foreach (var resource in root.EnumerateArray())
        {
            var provides = (PlexJson.Str(resource, "provides") ?? "").Split(',', StringSplitOptions.TrimEntries);
            var machine = PlexJson.Str(resource, "clientIdentifier");
            if (!provides.Contains("server") || string.IsNullOrEmpty(machine))
                continue;
            var owned = resource.TryGetProperty("owned", out var o) && (o.ValueKind == JsonValueKind.True || (o.ValueKind == JsonValueKind.Number && o.GetInt32() == 1));
            servers.Add(new SelfImport.SelfImportServer(machine, PlexJson.Str(resource, "name") ?? machine, owned, PlexJson.Str(resource, "accessToken")));
        }
        return servers;
    }

    private static Uri? ThumbOf(string? thumb) =>
        Uri.TryCreate(thumb, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    private static DateTimeOffset? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}

/// <summary>
/// Kind, title, year and GUIDs per Plex metadata id (watchlist entries), 24 h in memory (singleton, D155 (h) "cache per
/// GUID"). Holds no tokens.
/// </summary>
public sealed class PlexGuidCache(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    private const int MaxEntries = 20_000;

    private readonly ConcurrentDictionary<string, (Entry Value, DateTimeOffset At)> _entries = new(StringComparer.Ordinal);

    internal sealed record Entry(string? Type, string? Title, int? Year, IReadOnlyList<WatchlistExternalId> Ids);

    internal Entry? TryGet(string id) =>
        _entries.TryGetValue(id, out var hit) && time.GetUtcNow() - hit.At < Lifetime ? hit.Value : null;

    internal void Set(string id, Entry entry)
    {
        if (_entries.Count >= MaxEntries)
            _entries.Clear();
        _entries[id] = (entry, time.GetUtcNow());
    }
}
