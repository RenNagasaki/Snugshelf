using System.Globalization;
using Microsoft.AspNetCore.Routing.Template;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.Metadata.Collections;
using Snugshelf.Metadata.Items;
using Snugshelf.Metadata.Playlists;
using Snugshelf.Server.Auth;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// What the per-entry actions are decided by besides the entry: the caller, the operation the entries were answered by
/// (a raw request, or a document section's <c>source</c>) with its route and query values, and the parents the entries
/// belong to (the manual collection the caller may edit, the playlist and its full entry order).
/// </summary>
public sealed record EnrichmentRequest(Guid? CallerId, string? Operation, IReadOnlyDictionary<string, string> Values)
{
    public static readonly EnrichmentRequest None = new(null, null, new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>The caller signed in with an API key, which account management operations refuse (D138).</summary>
    public bool ApiKeyCaller { get; init; }

    /// <summary>The manual collection the entries are members of, set only when the caller may change its titles.</summary>
    public Guid? EditableCollectionId { get; init; }

    /// <summary>The playlist the entries belong to (playlists are always the caller's own).</summary>
    public Guid? PlaylistId { get; init; }

    /// <summary>Every entry id of <see cref="PlaylistId"/> in order, when the whole playlist was answered.</summary>
    public IReadOnlyList<string>? PlaylistOrder { get; init; }

    public Guid? GuidValue(string name) =>
        Values.TryGetValue(name, out var text) && Guid.TryParse(text, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>The request of <paramref name="operation"/> with <paramref name="values"/> (route values win over query values).</summary>
    public static EnrichmentRequest For(Guid? callerId, string? operation, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var request = new EnrichmentRequest(callerId, operation, values);
        return operation == PlaylistOperation ? request with { PlaylistId = request.GuidValue("id") } : request;
    }

    internal const string PlaylistOperation = "getPlaylist";
    internal const string ItemListOperation = "listItems";
    internal const string CollectionIdValue = "collectionId";
}

/// <summary>Builds the <see cref="EnrichmentRequest"/> of a raw request or of a document section's source.</summary>
public interface IEnrichmentRequests
{
    Task<EnrichmentRequest> ForHttpAsync(HttpContext http, string operation, CancellationToken cancellationToken);

    /// <summary>The request a section's <paramref name="source"/> stands for, with the caller of the current HTTP request.</summary>
    EnrichmentRequest ForSource(DataSource? source, bool callerIsAdmin);
}

/// <summary>Whether a collection is a manual one whose titles the user may change (<c>changeCollectionItems</c>).</summary>
public interface ICollectionEditCheck
{
    Task<bool> IsEditableManualAsync(Guid userId, bool isAdmin, Guid collectionId, CancellationToken cancellationToken);
}

public sealed class CollectionEditCheck(ItemService items, IDbContextFactory<SnugshelfDbContext> contexts) : ICollectionEditCheck
{
    public async Task<bool> IsEditableManualAsync(Guid userId, bool isAdmin, Guid collectionId, CancellationToken cancellationToken)
    {
        if (await items.ViewerAsync(userId, isAdmin, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return false;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var collection = await CollectionAccess.FindAsync(db, viewer, collectionId, cancellationToken).ConfigureAwait(false);
        return collection is { Kind: CollectionKind.Manual } && CollectionAccess.CanEdit(viewer, collection);
    }
}

/// <summary>The entry ids of the caller's own playlist in order, as <c>getPlaylist</c> answers them (only entries the caller sees).</summary>
public interface IPlaylistOrderLookup
{
    Task<IReadOnlyList<string>?> OrderAsync(Guid userId, bool isAdmin, Guid playlistId, CancellationToken cancellationToken);
}

public sealed class PlaylistOrderLookup(ItemService items, PlaylistService playlists) : IPlaylistOrderLookup
{
    public async Task<IReadOnlyList<string>?> OrderAsync(Guid userId, bool isAdmin, Guid playlistId, CancellationToken cancellationToken)
    {
        if (await items.ViewerAsync(userId, isAdmin, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return null;
        var playlist = (await playlists.GetAsync(viewer, playlistId, cancellationToken).ConfigureAwait(false)).Value;
        return playlist is null ? null : [.. playlist.Entries.Select(e => e.EntryId.ToString())];
    }
}

public sealed class EnrichmentRequests(
    IHttpContextAccessor accessor,
    EndpointDataSource endpoints,
    ICollectionEditCheck collections,
    IPlaylistOrderLookup playlists) : IEnrichmentRequests
{
    public async Task<EnrichmentRequest> ForHttpAsync(HttpContext http, string operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in http.Request.Query)
            if (value.Count > 0 && value[0] is { } text)
                values[name] = text;
        foreach (var (name, value) in http.Request.RouteValues)
            if (Convert.ToString(value, CultureInfo.InvariantCulture) is { } text)
                values[name] = text;
        var request = EnrichmentRequest.For(SnugshelfClaims.UserId(http.User), operation, values) with { ApiKeyCaller = SnugshelfClaims.IsApiKey(http.User) };
        return await CompleteAsync(request, SnugshelfClaims.IsAdmin(http.User), cancellationToken).ConfigureAwait(false);
    }

    public EnrichmentRequest ForSource(DataSource? source, bool callerIsAdmin)
    {
        var user = accessor.HttpContext?.User;
        var caller = user is null ? null : SnugshelfClaims.UserId(user);
        var request = (source is null
            ? EnrichmentRequest.None with { CallerId = caller }
            : EnrichmentRequest.For(caller, source.Operation, ValuesOf(source))) with { ApiKeyCaller = user is not null && SnugshelfClaims.IsApiKey(user) };
        var cancellationToken = accessor.HttpContext?.RequestAborted ?? CancellationToken.None;
        // The resolver's data step is synchronous; ASP.NET Core has no synchronization context, so waiting cannot deadlock.
        if (NeedsPlaylistOrder(request))
            request = request with { PlaylistOrder = playlists.OrderAsync(request.CallerId!.Value, callerIsAdmin, request.PlaylistId!.Value, cancellationToken).GetAwaiter().GetResult() };
        if (!NeedsLookup(request))
            return request;
        return CompleteAsync(request, callerIsAdmin, cancellationToken).GetAwaiter().GetResult();
    }

    private static bool NeedsLookup(EnrichmentRequest request) =>
        request is { CallerId: not null, Operation: EnrichmentRequest.ItemListOperation } && request.GuidValue(EnrichmentRequest.CollectionIdValue) is not null;

    /// <summary>
    /// A document section over <c>getPlaylist</c> carries its entries inline (at most 60), not the <c>PlaylistView</c>, so
    /// the moves need the whole order from the playlist itself; a raw answer brings it in its own body.
    /// </summary>
    private static bool NeedsPlaylistOrder(EnrichmentRequest request) =>
        request is { CallerId: not null, Operation: EnrichmentRequest.PlaylistOperation, PlaylistId: not null, PlaylistOrder: null };

    private async Task<EnrichmentRequest> CompleteAsync(EnrichmentRequest request, bool callerIsAdmin, CancellationToken cancellationToken)
    {
        if (!NeedsLookup(request))
            return request;
        var collectionId = request.GuidValue(EnrichmentRequest.CollectionIdValue)!.Value;
        return await collections.IsEditableManualAsync(request.CallerId!.Value, callerIsAdmin, collectionId, cancellationToken).ConfigureAwait(false)
            ? request with { EditableCollectionId = collectionId }
            : request;
    }

    /// <summary>The query values of the source URL and the route values of its operation's GET route.</summary>
    private Dictionary<string, string> ValuesOf(DataSource source)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var url = source.Url;
        var queryStart = url.IndexOf('?', StringComparison.Ordinal);
        var path = queryStart < 0 ? url : url[..queryStart];
        if (queryStart >= 0)
            foreach (var (name, value) in QueryHelpers.ParseQuery(url[queryStart..]))
                if (value.Count > 0 && value[0] is { } text)
                    values[name] = text;
        foreach (var endpoint in endpoints.Endpoints.OfType<RouteEndpoint>())
        {
            if (endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName != source.Operation
                || endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Get) != true)
                continue;
            var routeValues = new RouteValueDictionary();
            if (!new TemplateMatcher(new RouteTemplate(endpoint.RoutePattern), new RouteValueDictionary()).TryMatch(path, routeValues))
                continue;
            foreach (var (name, value) in routeValues)
                if (Convert.ToString(value, CultureInfo.InvariantCulture) is { } text)
                    values[name] = text;
            break;
        }
        return values;
    }
}
