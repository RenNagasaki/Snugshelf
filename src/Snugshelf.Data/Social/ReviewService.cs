using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Avatars;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Notices;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Users;
using Snugshelf.Data.Items;

namespace Snugshelf.Data.Social;

/// <summary>One review: author, text, the author's own rating of the title (0 to 100, <c>null</c> = none) and the dates.</summary>
public sealed record ItemReviewView(Guid Id, UserBrief Author, string Text, int? Rating, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>The reviews of a title, newest first; <see cref="CanWrite"/> = the caller may write one (not a guest, not disabled).</summary>
public sealed record ItemReviewList(IReadOnlyList<ItemReviewView> Items, bool CanWrite);

/// <summary>
/// Reviews (D155 (f)): one per user and movie or show; visible to everyone who sees the title, written by users that are
/// neither guests nor disabled, edited and deleted by the author, deleted by admins. Reviews of users the viewer blocked
/// are hidden for the viewer (<see cref="SocialBlocks"/>), and others can report a review to the admins.
/// </summary>
public sealed class ReviewService(IDbContextFactory<SnugshelfDbContext> contexts, IUserAvatarUrls avatars, IAdminNotices notices, IItemKinds kinds, TimeProvider time)
{
    public async Task<SocialResult<ItemReviewList>> ListAsync(ItemViewer viewer, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await CheckItemAsync(db, viewer, itemId, cancellationToken).ConfigureAwait(false) is { } problem)
            return problem.Failure<ItemReviewList>();
        var rows = await SocialBlocks.ReviewsFor(db, viewer.UserId).Where(r => r.ItemId == itemId)
            .Join(db.Users.AsNoTracking(), r => r.UserId, u => u.Id, (r, u) => new { Review = r, u.Name, u.AvatarFile })
            .OrderByDescending(r => r.Review.CreatedAt).ThenByDescending(r => r.Review.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var authors = rows.Select(r => r.Review.UserId).ToList();
        var ratings = await db.UserItemStates.AsNoTracking().Where(s => s.ItemId == itemId && authors.Contains(s.UserId) && s.Rating != null)
            .Select(s => new { s.UserId, s.Rating }).ToDictionaryAsync(s => s.UserId, s => s.Rating, cancellationToken).ConfigureAwait(false);
        var items = rows.Select(r => new ItemReviewView(
            r.Review.Id,
            new UserBrief(r.Review.UserId, r.Name, avatars.For(r.Review.UserId, r.AvatarFile)),
            r.Review.Text,
            ratings.GetValueOrDefault(r.Review.UserId),
            r.Review.CreatedAt,
            r.Review.UpdatedAt)).ToList();
        var canWrite = await MayWriteAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        return SocialResult<ItemReviewList>.Ok(new ItemReviewList(items, canWrite));
    }

    /// <summary>Creates or replaces the caller's review; the text is trimmed and must then hold 1 to <see cref="ItemReview.MaxTextLength"/> characters.</summary>
    public async Task<SocialResult<ItemReviewView>> SaveOwnAsync(ItemViewer viewer, Guid itemId, string? text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        var trimmed = text?.Trim() ?? string.Empty;
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await MayWriteAsync(db, viewer.UserId, cancellationToken).ConfigureAwait(false))
            return SocialResult<ItemReviewView>.Fail(403, SocialErrors.ReviewForbidden, "Guests and disabled users do not write reviews.");
        if (trimmed.Length is 0 or > ItemReview.MaxTextLength)
        {
            var length = ProblemText.Of("problems.review.text_invalid.length", ("max", ItemReview.MaxTextLength));
            return SocialResult<ItemReviewView>.Fail(400, SocialErrors.ReviewTextInvalid, $"The text holds 1 to {ItemReview.MaxTextLength} characters.", length,
                [new ProblemField("text", length)]);
        }
        if (await CheckItemAsync(db, viewer, itemId, cancellationToken).ConfigureAwait(false) is { } problem)
            return problem.Failure<ItemReviewView>();

        var review = await UpsertAsync(db, viewer.UserId, itemId, trimmed, cancellationToken).ConfigureAwait(false);
        if (review is null)
        {
            // A parallel first save of the same user won the unique index; this one becomes an edit of it.
            await using var retry = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            review = await UpsertAsync(retry, viewer.UserId, itemId, trimmed, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The review could not be saved.");
        }
        var author = await db.Users.AsNoTracking().Where(u => u.Id == viewer.UserId).Select(u => new { u.Name, u.AvatarFile })
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var rating = await db.UserItemStates.AsNoTracking().Where(s => s.ItemId == itemId && s.UserId == viewer.UserId)
            .Select(s => s.Rating).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return SocialResult<ItemReviewView>.Ok(new ItemReviewView(
            review.Id, new UserBrief(viewer.UserId, author.Name, avatars.For(viewer.UserId, author.AvatarFile)), review.Text, rating, review.CreatedAt, review.UpdatedAt));
    }

    /// <summary>Deletes the caller's review of a title the caller sees.</summary>
    public async Task<SocialResult<bool>> DeleteOwnAsync(ItemViewer viewer, Guid itemId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await CheckItemAsync(db, viewer, itemId, cancellationToken).ConfigureAwait(false) is { } problem)
            return problem;
        var deleted = await db.ItemReviews.Where(r => r.ItemId == itemId && r.UserId == viewer.UserId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted > 0 ? SocialResult<bool>.Ok(true) : NotFound<bool>();
    }

    /// <summary>
    /// Reports a foreign review the viewer sees to the admins (<see cref="ContentReports"/>). Own review: 400
    /// <c>social.report_own</c>; unknown, on a title the viewer does not see or by a user the viewer blocked: 404.
    /// </summary>
    public async Task<SocialResult<bool>> ReportAsync(ItemViewer viewer, Guid reviewId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var review = await db.ItemReviews.AsNoTracking().Where(r => r.Id == reviewId).Select(r => new { r.UserId, r.ItemId, r.Text })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (review is null)
            return NotFound<bool>();
        if (review.UserId == viewer.UserId)
            return SocialResult<bool>.Fail(400, SocialErrors.ReportOwn, "You cannot report your own review.");
        var visible = await SocialBlocks.ReviewsFor(db, viewer.UserId)
            .AnyAsync(r => r.Id == reviewId && db.VisibleItemsFor(viewer).Any(i => i.Id == r.ItemId), cancellationToken).ConfigureAwait(false);
        if (!visible)
            return NotFound<bool>();
        await ContentReports.RaiseAsync(notices, db, $"review:{reviewId:D}", $"review {reviewId:D} of item {review.ItemId:D}", viewer.UserId, review.UserId,
            review.Text, cancellationToken).ConfigureAwait(false);
        return SocialResult<bool>.Ok(true);
    }

    /// <summary>Admin deletion of any review.</summary>
    public async Task<SocialResult<bool>> DeleteAsync(Guid reviewId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await db.ItemReviews.Where(r => r.Id == reviewId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        return deleted > 0 ? SocialResult<bool>.Ok(true) : NotFound<bool>();
    }

    /// <summary><c>null</c> when a parallel insert of the same user and item won.</summary>
    private async Task<ItemReview?> UpsertAsync(SnugshelfDbContext db, Guid userId, Guid itemId, string text, CancellationToken cancellationToken)
    {
        var now = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
        var review = await db.ItemReviews.SingleOrDefaultAsync(r => r.UserId == userId && r.ItemId == itemId, cancellationToken).ConfigureAwait(false);
        if (review is null)
        {
            review = new ItemReview { UserId = userId, ItemId = itemId, Text = text, CreatedAt = now, UpdatedAt = now };
            db.ItemReviews.Add(review);
        }
        else
        {
            review.Text = text;
            review.UpdatedAt = now;
        }
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return review;
        }
        catch (DbUpdateException) when (db.Entry(review).State == EntityState.Added)
        {
            return null;
        }
    }

    private static Task<bool> MayWriteAsync(SnugshelfDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && !u.IsGuest && !u.Disabled && !u.IsSystem, cancellationToken);

    /// <summary>The item must be a movie or show the viewer sees; <c>null</c> = fine.</summary>
    private async Task<SocialResult<bool>?> CheckItemAsync(SnugshelfDbContext db, ItemViewer viewer, Guid itemId, CancellationToken cancellationToken)
    {
        var item = await db.VisibleItemsFor(viewer).Where(i => i.Id == itemId).Select(i => new { i.Kind })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return SocialResult<bool>.Fail(404, SocialErrors.ItemNotFound, "Item not found.");
        return kinds.DiscoverKindOf(item.Kind) is not null
            ? null
            : SocialResult<bool>.Fail(400, SocialErrors.ReviewKindUnsupported, "Only movies and shows have reviews.");
    }

    private static SocialResult<T> NotFound<T>() => SocialResult<T>.Fail(404, SocialErrors.ReviewNotFound, "Review not found.");
}
