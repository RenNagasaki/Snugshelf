using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Data.Notifications;

/// <summary>One notification row as its addon sees it.</summary>
public sealed record AddonNotificationRowInfo(Guid Id, Guid UserId, string DedupeKey, DateTimeOffset CreatedAt);

/// <summary>
/// The rows of one addon's notification kinds (<c>&lt;addonId&gt;:&lt;kind&gt;</c>) on the context of the caller, tombstones
/// included. Deleting removes the row itself, so its dedupe key is free again; no client event follows.
/// </summary>
public static class AddonNotificationRows
{
    /// <summary>At most <paramref name="take"/> rows of the full kind of all users, ordered by id.</summary>
    public static Task<List<AddonNotificationRowInfo>> ListAsync(SnugshelfDbContext db, string kind, Guid? afterId, int take, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rows = db.UserNotifications.AsNoTracking().Where(n => n.Kind == kind);
        if (afterId is { } after)
            rows = rows.Where(n => n.Id.CompareTo(after) > 0);
        return rows.OrderBy(n => n.Id).Take(take)
            .Select(n => new AddonNotificationRowInfo(n.Id, n.UserId, n.DedupeKey, n.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    public static Task<int> DeleteAsync(SnugshelfDbContext db, string addonId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        ArgumentNullException.ThrowIfNull(ids);
        var prefix = addonId + ":";
        var wanted = ids.Distinct().ToList();
        return db.UserNotifications.Where(n => wanted.Contains(n.Id) && n.Kind.StartsWith(prefix)).ExecuteDeleteAsync(cancellationToken);
    }

    public static Task<int> DeleteForUserAsync(SnugshelfDbContext db, Guid userId, string kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.UserNotifications.Where(n => n.UserId == userId && n.Kind == kind).ExecuteDeleteAsync(cancellationToken);
    }
}
