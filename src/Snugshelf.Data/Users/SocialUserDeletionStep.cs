using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Entities;

namespace Snugshelf.Data.Users;

/// <summary>
/// Deletion table (ARCHITECTURE section 7, D37, D155, D160, D164): reviews, recommendations sent and received,
/// notifications, the YouTube account link with its mutes, seen video ids, feed entry states of every source kind and
/// feed follows (the YouTube token is revoked after the commit by the YouTube module's own step), personal collections
/// and blocks in both directions go with the user; <c>ItemCollection.AddedByUserId</c> of shared collections is nulled
/// (the membership stays).
/// </summary>
internal sealed class SocialUserDeletionStep : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } =
        [
            "ItemReview", "Recommendation", "UserNotification", "YouTubeAccountLink", "YouTubeChannelMute", "YouTubeSeenVideo", "FeedEntryState",
            "FeedFollow", "Collection", "ItemCollection", "UserBlock",
        ];

    public int Order => 40;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var userId = context.UserId;
        await db.ItemReviews.Where(r => r.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Recommendations.Where(r => r.FromUserId == userId || r.ToUserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserNotifications.Where(n => n.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeAccountLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeChannelMutes.Where(m => m.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.YouTubeSeenVideos.Where(v => v.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.FeedEntryStates.Where(s => s.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.FeedFollows.Where(f => f.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserBlocks.Where(b => b.BlockerUserId == userId || b.BlockedUserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var personal = db.Collections.Where(c => c.OwnerUserId == userId && c.Kind != CollectionKind.Provider).Select(c => c.Id);
        await db.ItemCollections.Where(m => personal.Contains(m.CollectionId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Collections.Where(c => c.OwnerUserId == userId && c.Kind != CollectionKind.Provider).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ItemCollections.Where(m => m.AddedByUserId == userId)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.AddedByUserId, (Guid?)null), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Deletes the user's avatar file after the commit (D155). Registered with the avatar store; names no table because
/// <c>User.AvatarFile</c> goes with the user row.
/// </summary>
public sealed class AvatarFileUserDeletionStep(IAvatarStore avatars) : IUserDeletionStep
{
    public IReadOnlyList<string> Tables { get; } = [];

    public int Order => 90;

    public async Task ApplyAsync(SnugshelfDbContext db, UserDeletionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var file = await db.Users.AsNoTracking().Where(u => u.Id == context.UserId).Select(u => u.AvatarFile)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (file is not null)
            context.AfterCommit.Add(new Lifecycle.AfterCommit(() => avatars.Delete(file)));
    }
}
