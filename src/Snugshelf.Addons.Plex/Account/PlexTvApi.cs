using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Addons.Plex;

/// <summary>A plex.tv user as the owner sees it. <see cref="Id"/> is the account key on the server, <see cref="Uuid"/> the one of the community API.</summary>
internal sealed record PlexUserProfile(string Id, string? Uuid, string Title, Uri? Thumb);

/// <summary>
/// plex.tv, discover, metadata and community calls (IMPORT "Unofficial Plex endpoints"). Every returned value fits
/// <see cref="ImportRules"/>.
/// </summary>
internal sealed class PlexTvApi(PlexClient client, PlexGuidCache guids, AddonContext context)
{
    private const int WatchlistPageSize = 100;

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

    /// <summary>Owner, friends and home users of the owner token, by account key.</summary>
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
                    if (Profile((string?)user.Attribute("id"), (string?)user.Attribute("uuid"), (string?)user.Attribute("title"),
                        (string?)user.Attribute("username"), (string?)user.Attribute("thumb")) is { } profile)
                        result.TryAdd(profile.Id, profile);
                }
            }
            catch (XmlException)
            {
                // Plex Home is optional; an unreadable list only means no home users.
            }
        }
        return result;
    }

    /// <summary>The own watchlist of any plex.tv account, through discover.</summary>
    public async Task<ImportWatchlistRead> ReadOwnWatchlistAsync(string token, string? clientIdentifier, CancellationToken cancellationToken)
    {
        var entries = new List<ImportWatchlistEntry>();
        var start = 0;
        while (true)
        {
            var call = new PlexCall(HttpMethod.Get, PlexClient.Discover, "library/sections/watchlist/all", token, ClientIdentifier: clientIdentifier,
                Start: start, Size: WatchlistPageSize);
            var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
            if (answer.Status is HttpStatusCode.NotFound)
                return ImportWatchlistRead.Hidden;
            if (!answer.IsSuccess)
                throw PlexClient.Failure(call, answer.Status);
            var container = PlexClient.Container(answer.Body, call.Relative);
            var count = 0;
            foreach (var entry in PlexJson.Array(container, "Metadata"))
            {
                count++;
                if (await ResolveAsync(token, PlexJson.Str(entry, "ratingKey"), entry, clientIdentifier, cancellationToken).ConfigureAwait(false) is { } resolved)
                    entries.Add(resolved with { AddedAt = PlexJson.Time(entry, "watchlistedAt") });
            }
            start += count;
            var total = PlexJson.Long(container, "totalSize");
            if (count < WatchlistPageSize || (total is { } t && start >= t))
                return new ImportWatchlistRead(entries, false);
        }
    }

    /// <summary>
    /// A friend's watchlist through the community GraphQL query with the owner token. 403, 404, GraphQL errors or no user mean
    /// the friend's privacy setting hides it.
    /// </summary>
    public async Task<ImportWatchlistRead> ReadFriendWatchlistAsync(string ownerToken, string uuid, CancellationToken cancellationToken)
    {
        var entries = new List<ImportWatchlistEntry>();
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
                return ImportWatchlistRead.Hidden;
            if (!answer.IsSuccess)
                throw PlexClient.Failure(call, answer.Status);
            var root = PlexClient.Root(answer.Body, call.Relative);
            if (root.ValueKind != JsonValueKind.Object)
                throw PlexClient.BadResponse("community.plex.tv sent no GraphQL answer.");
            if (PlexJson.Array(root, "errors").Any())
                return ImportWatchlistRead.Hidden;
            var watchlist = PlexJson.Object(root, "data") is { } data && PlexJson.Object(data, "user") is { } user ? PlexJson.Object(user, "watchlist") : null;
            if (watchlist is not { } list)
                return ImportWatchlistRead.Hidden;
            foreach (var node in PlexJson.Array(list, "nodes"))
            {
                if (await ResolveAsync(ownerToken, PlexJson.Str(node, "id"), node, null, cancellationToken).ConfigureAwait(false) is { } resolved)
                    entries.Add(resolved);
            }
            var page = PlexJson.Object(list, "pageInfo");
            var next = page is { } p && p.TryGetProperty("hasNextPage", out var more) && more.ValueKind == JsonValueKind.True ? PlexJson.Str(p, "endCursor") : null;
            if (string.IsNullOrEmpty(next) || next == after)
                return new ImportWatchlistRead(entries, false);
            after = next;
        }
    }

    /// <summary><c>POST api/v2/pins?strong=true</c>: a PIN the user confirms on <c>app.plex.tv/auth</c>.</summary>
    public async Task<(string Id, string Code, DateTimeOffset ExpiresAt)> CreatePinAsync(string clientIdentifier, CancellationToken cancellationToken)
    {
        var call = new PlexCall(HttpMethod.Post, PlexClient.PlexTv, "api/v2/pins?strong=true", null, ClientIdentifier: clientIdentifier);
        var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (!answer.IsSuccess)
            throw PlexClient.Failure(call, answer.Status);
        var root = PlexClient.Root(answer.Body, call.Relative);
        if (PlexValues.Opaque(PlexJson.Str(root, "id")) is not { } id || PlexValues.Opaque(PlexJson.Str(root, "code")) is not { } code)
            throw PlexClient.BadResponse("plex.tv sent no usable PIN.");
        return (id, code, ParseTime(PlexJson.Str(root, "expiresAt")) ?? context.TimeProvider.GetUtcNow().AddMinutes(15));
    }

    /// <summary><c>GET api/v2/pins/{id}</c>: the token once confirmed; 404 or past <c>expiresAt</c> is expired.</summary>
    public async Task<ImportPinCheck> CheckPinAsync(string clientIdentifier, string pinId, CancellationToken cancellationToken)
    {
        var call = new PlexCall(HttpMethod.Get, PlexClient.PlexTv, "api/v2/pins/" + Uri.EscapeDataString(pinId), null, ClientIdentifier: clientIdentifier);
        var answer = await client.SendAsync(call, cancellationToken).ConfigureAwait(false);
        if (answer.Status == HttpStatusCode.NotFound)
            return new ImportPinCheck(null, true);
        if (!answer.IsSuccess)
            throw PlexClient.Failure(call, answer.Status);
        var root = PlexClient.Root(answer.Body, call.Relative);
        if (PlexJson.Str(root, "authToken") is { Length: > 0 } token)
            return new ImportPinCheck(PlexValues.Opaque(token) ?? throw PlexClient.BadResponse("plex.tv sent no usable token."), false);
        return new ImportPinCheck(null, ParseTime(PlexJson.Str(root, "expiresAt")) is { } expires && expires <= context.TimeProvider.GetUtcNow());
    }

    /// <summary><c>GET api/v2/resources?includeHttps=1</c>: the servers of the user (<c>provides</c> has <c>server</c>).</summary>
    public async Task<IReadOnlyList<ImportServer>> GetServersAsync(string token, string clientIdentifier, CancellationToken cancellationToken)
    {
        var root = await GetPlexTvAsync(token, "api/v2/resources?includeHttps=1", clientIdentifier, cancellationToken).ConfigureAwait(false);
        if (root.ValueKind != JsonValueKind.Array)
            throw PlexClient.BadResponse("plex.tv sent no resource list.");
        var servers = new List<ImportServer>();
        foreach (var resource in root.EnumerateArray())
        {
            var provides = (PlexJson.Str(resource, "provides") ?? "").Split(',', StringSplitOptions.TrimEntries);
            if (!provides.Contains("server") || PlexValues.InstanceKey(PlexJson.Str(resource, "clientIdentifier")) is not { } machine)
                continue;
            var owned = resource.TryGetProperty("owned", out var o)
                && (o.ValueKind == JsonValueKind.True || (o.ValueKind == JsonValueKind.Number && PlexJson.Long(resource, "owned") == 1));
            servers.Add(new ImportServer(machine, PlexValues.Title(PlexJson.Str(resource, "name")) ?? machine, owned,
                PlexValues.Opaque(PlexJson.Str(resource, "accessToken"))));
        }
        return servers;
    }

    /// <summary>Every <c>tmdb://</c>, <c>tvdb://</c> and <c>imdb://</c> id once; a title may carry several TVDB ids.</summary>
    private static List<ImportExternalId> AllIds(IEnumerable<string> guidIds)
    {
        var ids = new List<ImportExternalId>();
        foreach (var guid in guidIds)
        {
            var separator = guid.IndexOf("://", StringComparison.Ordinal);
            if (separator <= 0)
                continue;
            var id = new ImportExternalId(guid[..separator], guid[(separator + 3)..].Split('?')[0]);
            if (id.Provider is "imdb" or "tmdb" or "tvdb" && PlexValues.IsExternalId(id.Provider, id.Value) && !ids.Contains(id))
                ids.Add(id);
        }
        return ids;
    }

    /// <summary>
    /// The entry of a Plex metadata id. <c>null</c> for anything but a movie or a show and without a title; <paramref name="listed"/>
    /// gives <c>type</c> and <c>title</c> where the metadata has none.
    /// </summary>
    private async Task<ImportWatchlistEntry?> ResolveAsync(string token, string? plexId, JsonElement listed, string? clientIdentifier, CancellationToken cancellationToken)
    {
        if (PlexValues.ItemKey(plexId) is not { } id)
            return null;
        var type = PlexJson.Str(listed, "type");
        var title = PlexJson.Str(listed, "title");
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
                    PlexJson.Int(metadata, "year"),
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
            "movie" => ImportWatchlistKinds.Movie,
            "show" => ImportWatchlistKinds.Series,
            _ => null,
        };
        var name = FirstText(resolved.Title, title);
        return kind is null || name is null ? null : new ImportWatchlistEntry(kind, name, resolved.Year, resolved.Ids, null);
    }

    private static PlexUserProfile? Profile(JsonElement e) =>
        Profile(PlexJson.Str(e, "id"), PlexJson.Str(e, "uuid"), PlexJson.Str(e, "title"), PlexJson.Str(e, "username"), PlexJson.Str(e, "thumb"));

    private static PlexUserProfile? Profile(string? id, string? uuid, string? title, string? username, string? thumb) =>
        PlexValues.AccountKey(id) is { } key ? new PlexUserProfile(key, uuid, FirstText(title, username) ?? key, ThumbOf(thumb)) : null;

    private static Uri? ThumbOf(string? thumb) =>
        Uri.TryCreate(thumb, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;

    private static string? FirstText(params string?[] values) =>
        values.Select(v => PlexValues.Title(v?.Trim())?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    private static DateTimeOffset? ParseTime(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}
