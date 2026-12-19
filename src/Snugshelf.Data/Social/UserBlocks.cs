using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notifications;
using Snugshelf.Core.Users;

namespace Snugshelf.Data.Social;

/// <summary>A user the caller blocked, with the time of the block.</summary>
public sealed record BlockedUserView(UserBrief User, DateTimeOffset CreatedAt);

/// <summary>
/// The one query helper of blocks (VIEWS.md 8.2): every read of reviews, recommendations and recommendation
/// notifications for a viewer goes through it, so a blocked user's content is hidden for the blocker everywhere.
/// Hiding is per blocker only; the blocked user still sees everything.
/// </summary>
public static class SocialBlocks
{
    /// <summary>Reviews the viewer sees: without those of users the viewer blocked.</summary>
    public static IQueryable<ItemReview> ReviewsFor(SnugshelfDbContext db, Guid viewerId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.ItemReviews.AsNoTracking().Where(r => !db.UserBlocks.Any(b => b.BlockerUserId == viewerId && b.BlockedUserId == r.UserId));
    }

    /// <summary>Recommendations to the viewer from users the viewer did not block.</summary>
    public static IQueryable<Recommendation> RecommendationsFor(SnugshelfDbContext db, Guid viewerId)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Recommendations.AsNoTracking()
            .Where(r => r.ToUserId == viewerId && !db.UserBlocks.Any(b => b.BlockerUserId == viewerId && b.BlockedUserId == r.FromUserId));
    }

    /// <summary>Whether <paramref name="blockerId"/> blocked <paramref name="blockedId"/>.</summary>
    public static Task<bool> BlocksAsync(SnugshelfDbContext db, Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.UserBlocks.AnyAsync(b => b.BlockerUserId == blockerId && b.BlockedUserId == blockedId, cancellationToken);
    }

    /// <summary>
    /// <paramref name="rows"/> (the viewer's notifications) without the recommendation notifications of blocked senders,
    /// also those created before the block. The sender is only in the payload, so the rows are matched by their dedupe key.
    /// </summary>
    public static async Task<IQueryable<UserNotification>> HideBlockedAsync(IQueryable<UserNotification> rows, SnugshelfDbContext db, Guid viewerId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(db);
        var hidden = await db.Recommendations.AsNoTracking()
            .Where(r => r.ToUserId == viewerId && db.UserBlocks.Any(b => b.BlockerUserId == viewerId && b.BlockedUserId == r.FromUserId))
            .Select(r => r.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (hidden.Count == 0)
            return rows;
        var keys = hidden.Select(RecommendationService.DedupeKey).ToList();
        return rows.Where(n => n.Kind != NotificationKinds.Recommendation || !keys.Contains(n.DedupeKey));
    }
}

/// <summary>
/// Blocking other users (VIEWS.md 8.2, guideline 1.2): list, block (idempotent) and unblock the caller's blocks. A change
/// publishes <c>user-blocks</c> to the caller only.
/// </summary>
public sealed class UserBlockService(IDbContextFactory<SnugshelfDbContext> contexts, IUserAvatarUrls avatars, IEventBus events, TimeProvider time)
{
    /// <summary>The caller's blocks by name.</summary>
    public async Task<IReadOnlyList<BlockedUserView>> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.UserBlocks.AsNoTracking().Where(b => b.BlockerUserId == userId)
            .Join(db.Users.AsNoTracking(), b => b.BlockedUserId, u => u.Id, (b, u) => new { u.Id, u.Name, u.NameKey, u.AvatarFile, b.CreatedAt })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.OrderBy(r => r.NameKey, StringComparer.Ordinal).ThenBy(r => r.Id)
            .Select(r => new BlockedUserView(new UserBrief(r.Id, r.Name, avatars.For(r.Id, r.AvatarFile)), r.CreatedAt))];
    }

    /// <summary>
    /// Blocks <paramref name="blockedId"/>; an existing block is fine. The caller: 400 <c>social.block_self</c>; an unknown
    /// or system user: 404 <c>social.block_unknown_user</c>.
    /// </summary>
    public async Task<SocialResult<bool>> BlockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        if (blockerId == blockedId)
            return SocialResult<bool>.Fail(400, SocialErrors.BlockSelf, "You cannot block yourself.");
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.Users.AsNoTracking().AnyAsync(u => u.Id == blockedId && !u.IsSystem, cancellationToken).ConfigureAwait(false))
            return SocialResult<bool>.Fail(404, SocialErrors.BlockUnknownUser, "User not found.");
        if (await SocialBlocks.BlocksAsync(db, blockerId, blockedId, cancellationToken).ConfigureAwait(false))
            return SocialResult<bool>.Ok(true);
        db.UserBlocks.Add(new UserBlock
        {
            BlockerUserId = blockerId,
            BlockedUserId = blockedId,
            CreatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()),
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            // A parallel block of the same pair won the unique index.
            await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (await SocialBlocks.BlocksAsync(check, blockerId, blockedId, cancellationToken).ConfigureAwait(false))
                return SocialResult<bool>.Ok(true);
            throw;
        }
        events.Publish(new UserBlocksChangedEvent(blockerId, blockedId, true));
        return SocialResult<bool>.Ok(true);
    }

    /// <summary>Removes the block of <paramref name="blockedId"/>; no block is fine.</summary>
    public async Task UnblockAsync(Guid blockerId, Guid blockedId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await db.UserBlocks.Where(b => b.BlockerUserId == blockerId && b.BlockedUserId == blockedId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
            events.Publish(new UserBlocksChangedEvent(blockerId, blockedId, false));
    }
}
