using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Requests;
using Snugshelf.Data;

namespace Snugshelf.Metadata.Discover;

/// <summary>
/// Local presence of a title for the request flow and the sync (D146). The system view (<c>null</c> viewer) is the admin
/// view of <c>VisibleItemsFor</c>: every library that is not being deleted, so a title the requester cannot see is never
/// downloaded again.
/// </summary>
public sealed class RequestAvailabilityCheck(IDbContextFactory<SnugshelfDbContext> contexts, IItemKinds kinds) : IRequestAvailabilityCheck
{
    public async Task<TitlePresence> PresenceAsync(
        ItemViewer? viewer, DiscoverKind kind, string tmdbId, bool is4K,
        IReadOnlyDictionary<int, IReadOnlyCollection<int>>? airedEpisodes, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tmdbId);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var key = (kind, tmdbId.Trim());
        var local = await LocalTitles.ReadAsync(db, kinds, viewer ?? ItemViewer.Admin(Guid.Empty), [key], cancellationToken).ConfigureAwait(false);
        return local.GetValueOrDefault(key, LocalTitle.None(kind)).Presence(is4K, airedEpisodes);
    }
}
