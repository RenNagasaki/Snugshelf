using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Requests;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;

namespace Snugshelf.Metadata.Notifications;

/// <summary>
/// <c>request-available</c> (D155): the requester hears once per request and quality (dedupe
/// <c>request:&lt;id&gt;:&lt;4k|standard&gt;</c>), only while the requester could still make that request (a user turned
/// guest, disabled or without the right hears nothing). The target is the visible local title when there is one, the
/// Discover title always.
/// </summary>
public sealed class RequestAvailableNotifier(
    IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, INotificationPublisher publisher, IItemKinds kinds)
{
    public async Task<bool> NotifyAsync(RequestBecameAvailable available, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(available);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == available.UserId && !u.IsSystem, cancellationToken).ConfigureAwait(false);
        if (user is null || !RequestRights.MayRequest(RequestPrincipal.Of(user, user.Role == UserRole.Admin), available.Is4K))
            return false;
        if (await visibility.GetViewerAsync(user.Id, cancellationToken).ConfigureAwait(false) is not { } viewer)
            return false;
        var titleKinds = kinds.TitlesOf(available.Kind);
        var (provider, key) = (available.CatalogueId.Provider, available.CatalogueId.Key);
        var items = db.VisibleItemsFor(viewer);
        // A catalogue id joins its items over ExternalId of the same provider id (D166).
        var local = await items.Where(i => titleKinds.Contains(i.Kind) && i.ParentId == null
                && db.ExternalIds.Any(e => e.ItemId == i.Id && e.Provider == provider && e.Value == key))
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.LibraryId }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var quality = available.Is4K ? "4k" : "standard";
        return await publisher.PublishAsync(new NotificationDraft(
            user.Id,
            NotificationKinds.RequestAvailable,
            $"request:{available.RequestId:D}:{quality}",
            new JsonObject { [NotificationPayloadKeys.RequestId] = available.RequestId.ToString("D"), [NotificationPayloadKeys.Is4K] = available.Is4K },
            TargetItemId: local?.Id,
            TargetLibraryId: local?.LibraryId,
            TargetKind: available.Kind,
            TargetCatalogueId: available.CatalogueId), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// <c>episode-on-shelf</c> (D155 (e)): an episode a scan inserted (<see cref="ItemsCreated"/>, so a re-scanned or
/// reactivated one never counts) notifies every user with its show on the watchlist since before the episode's
/// <c>CreatedAt</c>, when that user can see the episode (dedupe <c>episode:&lt;itemId&gt;</c>).
/// </summary>
public sealed class EpisodeOnShelfNotifier(
    IDbContextFactory<SnugshelfDbContext> contexts, IItemVisibilityCache visibility, INotificationPublisher publisher, IItemKinds kinds)
{
    private const int IdChunk = 500;

    public async Task<int> NotifyAsync(ItemsCreated created, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(created);
        var episodes = new List<(Guid Id, Guid SeasonId, Guid LibraryId, DateTimeOffset CreatedAt, int? AgeRating)>();
        var showOf = new Dictionary<Guid, Guid>();
        var watchers = new List<(Guid UserId, Guid ShowId, DateTimeOffset Since)>();
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            // The system view (every library not being deleted); each watcher's own view is checked per episode below.
            var items = db.VisibleItemsFor(ItemViewer.Admin(Guid.Empty));
            var entries = kinds.WithRole(ItemKindRole.SeriesEntry);
            var groups = kinds.WithRole(ItemKindRole.SeriesGroup);
            foreach (var chunk in created.ItemIds.Chunk(IdChunk))
            {
                var rows = await items.Where(i => chunk.Contains(i.Id) && entries.Contains(i.Kind) && i.ParentId != null)
                    .Select(i => new { i.Id, SeasonId = i.ParentId!.Value, i.LibraryId, i.CreatedAt, i.EffectiveAgeRating })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                episodes.AddRange(rows.Select(r => (r.Id, r.SeasonId, r.LibraryId, r.CreatedAt, r.EffectiveAgeRating)));
            }
            if (episodes.Count == 0)
                return 0;
            foreach (var chunk in episodes.Select(e => e.SeasonId).Distinct().Chunk(IdChunk))
            {
                var seasons = await items.Where(i => chunk.Contains(i.Id) && groups.Contains(i.Kind) && i.ParentId != null)
                    .Select(i => new { i.Id, ShowId = i.ParentId!.Value }).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var season in seasons)
                    showOf[season.Id] = season.ShowId;
            }
            foreach (var chunk in showOf.Values.Distinct().Chunk(IdChunk))
            {
                var rows = await db.UserItemStates.AsNoTracking().Where(s => chunk.Contains(s.ItemId) && s.WatchlistAddedAt != null)
                    .Select(s => new { s.UserId, s.ItemId, s.WatchlistAddedAt }).ToListAsync(cancellationToken).ConfigureAwait(false);
                watchers.AddRange(rows.Select(r => (r.UserId, r.ItemId, r.WatchlistAddedAt!.Value)));
            }
        }

        var notified = 0;
        foreach (var watcher in watchers)
        {
            if (await visibility.GetViewerAsync(watcher.UserId, cancellationToken).ConfigureAwait(false) is not { } viewer)
                continue;
            foreach (var episode in episodes)
            {
                if (!showOf.TryGetValue(episode.SeasonId, out var showId) || showId != watcher.ShowId || episode.CreatedAt <= watcher.Since
                    || !viewer.CanSee(episode.LibraryId, episode.AgeRating))
                    continue;
                if (await publisher.PublishAsync(new NotificationDraft(
                        watcher.UserId, NotificationKinds.EpisodeOnShelf, $"episode:{episode.Id:D}",
                        TargetItemId: episode.Id, TargetLibraryId: episode.LibraryId), cancellationToken).ConfigureAwait(false))
                    notified++;
            }
        }
        return notified;
    }
}
