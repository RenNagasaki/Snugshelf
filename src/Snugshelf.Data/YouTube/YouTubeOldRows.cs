using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Data.Addons;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.YouTube;

/// <summary>
/// The rows the image before the addon <c>snugshelf.youtube</c> reads: <c>YouTubeAccountLink</c>, <c>YouTubeChannelMute</c>,
/// <c>YouTubeSeenVideo</c> and <c>youtube-video</c> notifications. From store schema version 1 on a user's old rows stay
/// only while the addon store holds a <c>link</c> with the id of the old link row, so an unlink or a relink in the addon
/// clears them. A stored <c>link</c> that cannot be read keeps them. Before version 1 nothing was copied and nothing goes.
/// </summary>
public sealed partial class YouTubeOldRows(IDbContextFactory<SnugshelfDbContext> contexts, AddonStoreService store, ILogger<YouTubeOldRows> logger)
{
    /// <summary>The notification kind before the addon.</summary>
    public const string OldNotificationKind = "youtube-video";

    private const int UsersPerBatch = 200;

    /// <summary>The check for one user in its own transaction, after an unlink or a link; returns the number of deleted rows.</summary>
    public async Task<int> ClearForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await AddonRowLock.TakeAsync(db, YouTubeStoreLayout.AddonId, cancellationToken).ConfigureAwait(false);
        if (!await CopiedAsync(db, cancellationToken).ConfigureAwait(false))
            return 0;
        var oldLink = await db.YouTubeAccountLinks.Where(l => l.UserId == userId).Select(l => (Guid?)l.Id).SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        var stored = await store.GetAsync(db, YouTubeStoreLayout.AddonId, AddonStoreScope.User(userId), YouTubeStoreLayout.LinkKey, cancellationToken)
            .ConfigureAwait(false);
        if (Keeps(userId, oldLink, stored.Entry?.Value))
            return 0;
        var result = await DeleteAsync(db, [userId], int.MaxValue, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result.Deleted;
    }

    /// <summary>
    /// The check for every user on the caller's context and transaction, at most <paramref name="batchSize"/> rows per
    /// table; call it again while <see cref="HousekeepingStepResult.More"/> is set.
    /// </summary>
    public async Task<HousekeepingStepResult> ClearAllAsync(SnugshelfDbContext db, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        await AddonRowLock.TakeAsync(db, YouTubeStoreLayout.AddonId, cancellationToken).ConfigureAwait(false);
        if (!await CopiedAsync(db, cancellationToken).ConfigureAwait(false))
            return new HousekeepingStepResult(0);
        var owners = await db.YouTubeAccountLinks.Select(l => l.UserId)
            .Union(db.YouTubeChannelMutes.Select(m => m.UserId))
            .Union(db.YouTubeSeenVideos.Select(v => v.UserId))
            .Union(db.UserNotifications.Where(n => n.Kind == OldNotificationKind).Select(n => n.UserId))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        if (owners.Count == 0)
            return new HousekeepingStepResult(0);
        var oldLinks = await db.YouTubeAccountLinks.Select(l => new { l.UserId, l.Id }).ToDictionaryAsync(l => l.UserId, l => l.Id, cancellationToken)
            .ConfigureAwait(false);
        var stored = await StoredLinksAsync(db, cancellationToken).ConfigureAwait(false);
        var stale = owners.Where(u => !Keeps(u, oldLinks.TryGetValue(u, out var id) ? id : null, stored.GetValueOrDefault(u))).ToList();
        if (stale.Count == 0)
            return new HousekeepingStepResult(0);
        var result = await DeleteAsync(db, [.. stale.Take(UsersPerBatch)], batchSize, cancellationToken).ConfigureAwait(false);
        return result with { More = result.More || stale.Count > UsersPerBatch };
    }

    private static Task<bool> CopiedAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        db.AddonStates.AnyAsync(a => a.AddonId == YouTubeStoreLayout.AddonId && a.StoreSchemaVersion >= YouTubeStoreLayout.Version, cancellationToken);

    private bool Keeps(Guid userId, Guid? oldLink, string? storedLink)
    {
        if (storedLink is null)
            return false;
        if (YouTubeStoreLayout.LinkId(storedLink) is { } id)
            return id == oldLink;
        LogLinkUnreadable(logger, userId);
        return true;
    }

    private async Task<Dictionary<Guid, string>> StoredLinksAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        var links = new Dictionary<Guid, string>();
        Guid? after = null;
        do
        {
            var page = await store.ListUsersAsync(db, YouTubeStoreLayout.AddonId, YouTubeStoreLayout.LinkKey, after, AddonStoreService.MaxPageSize, cancellationToken)
                .ConfigureAwait(false);
            foreach (var entry in page.Entries)
                links[entry.UserId] = entry.Entry.Value;
            after = page.NextAfterUserId;
        }
        while (after is not null);
        return links;
    }

    private static async Task<HousekeepingStepResult> DeleteAsync(SnugshelfDbContext db, List<Guid> users, int batchSize, CancellationToken cancellationToken)
    {
        var links = await HousekeepingDelete.BatchAsync(db.YouTubeAccountLinks, l => users.Contains(l.UserId), batchSize, cancellationToken).ConfigureAwait(false);
        var mutes = await HousekeepingDelete.BatchAsync(db.YouTubeChannelMutes, m => users.Contains(m.UserId), batchSize, cancellationToken).ConfigureAwait(false);
        var seen = await HousekeepingDelete.BatchAsync(db.YouTubeSeenVideos, v => users.Contains(v.UserId), batchSize, cancellationToken).ConfigureAwait(false);
        var notifications = await HousekeepingDelete.BatchAsync(db.UserNotifications, n => n.Kind == OldNotificationKind && users.Contains(n.UserId), batchSize,
            cancellationToken).ConfigureAwait(false);
        return HousekeepingDelete.Combine(links, mutes, seen, notifications);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The stored YouTube link of user {UserId} cannot be read, the rows of the previous image stay")]
    private static partial void LogLinkUnreadable(ILogger logger, Guid userId);
}
