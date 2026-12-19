using Microsoft.EntityFrameworkCore;
using Snugshelf.Data.Housekeeping;
using Snugshelf.Data.Lifecycle;

namespace Snugshelf.Data.Notifications;

/// <summary>
/// Retention of the notification box (D155): entries older than <see cref="MaxAge"/> and every entry beyond the newest
/// <see cref="MaxPerUser"/> of a user go, tombstones included (they only have to outlive the events that could repeat).
/// </summary>
public sealed class NotificationRetentionStep(HousekeepingOptions options) : IHousekeepingStep
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(90);

    public const int MaxPerUser = 500;

    public string Name => "notifications";

    public int Order => 66;

    public async Task<HousekeepingStepResult> RunAsync(SnugshelfDbContext db, HousekeepingContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(context);
        var cutoff = context.Now - MaxAge;
        var old = await HousekeepingDelete.BatchAsync(db.UserNotifications, n => n.CreatedAt < cutoff, options.BatchSize, cancellationToken).ConfigureAwait(false);
        var all = db.UserNotifications;
        var beyond = await HousekeepingDelete.BatchAsync(db.UserNotifications,
            n => all.Count(m => m.UserId == n.UserId && (m.CreatedAt > n.CreatedAt || (m.CreatedAt == n.CreatedAt && m.Id.CompareTo(n.Id) > 0))) >= MaxPerUser,
            options.BatchSize, cancellationToken).ConfigureAwait(false);
        return HousekeepingDelete.Combine(old, beyond);
    }
}
