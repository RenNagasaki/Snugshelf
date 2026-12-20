using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Notifications;

namespace Snugshelf.Data.Notifications;

/// <summary>
/// <see cref="INotificationPublisher"/> (D155): a kind outside <see cref="INotificationKinds"/> is refused (D168), a kind the
/// user switched off creates nothing; the unique index on
/// (user, kind, dedupe key) turns a repeated or parallel draft into a no-op, also against a tombstone, so a deleted entry
/// never comes back. <c>notification</c> (<see cref="NotificationClientEvent.Created"/>) follows the commit.
/// </summary>
public sealed class NotificationPublisher(IDbContextFactory<SnugshelfDbContext> contexts, INotificationKinds kinds, IEventBus events, TimeProvider time)
    : INotificationPublisher
{
    public async Task<bool> PublishAsync(NotificationDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.DedupeKey);
        if (draft.DedupeKey.Length > UserNotification.MaxDedupeKeyLength)
            throw new ArgumentException($"The dedupe key is longer than {UserNotification.MaxDedupeKeyLength}.", nameof(draft));
        var payload = draft.Payload?.ToJsonString() ?? "{}";
        if (payload.Length > UserNotification.MaxPayloadLength)
            throw new ArgumentException($"The payload is longer than {UserNotification.MaxPayloadLength}.", nameof(draft));
        if (!(await kinds.RegisteredAsync(cancellationToken).ConfigureAwait(false)).Contains(draft.Kind))
            throw new InvalidOperationException($"The notification kind '{draft.Kind}' is not registered.");

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == draft.UserId && !u.IsSystem)
            .Select(u => new { u.NotificationPrefs }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (user is null || NotificationPrefsJson.Off(user.NotificationPrefs).Contains(draft.Kind))
            return false;
        if (await ExistsAsync(db, draft, cancellationToken).ConfigureAwait(false))
            return false;

        var row = new UserNotification
        {
            UserId = draft.UserId,
            Kind = draft.Kind,
            DedupeKey = draft.DedupeKey,
            TargetItemId = draft.TargetItemId,
            TargetLibraryId = draft.TargetLibraryId,
            TargetKind = draft.TargetKind,
            TargetCatalogueProvider = draft.TargetCatalogueId?.Provider,
            TargetCatalogueKey = draft.TargetCatalogueId?.Key,
            TargetAgeRating = draft.TargetAgeRating,
            PayloadJson = payload,
            CreatedAt = SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow()),
        };
        db.UserNotifications.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            await using var check = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            if (await ExistsAsync(check, draft, cancellationToken).ConfigureAwait(false))
                return false;
            throw;
        }
        events.Publish(new NotificationClientEvent(draft.UserId, NotificationClientEvent.Created, row.Id));
        return true;
    }

    private static Task<bool> ExistsAsync(SnugshelfDbContext db, NotificationDraft draft, CancellationToken cancellationToken) =>
        db.UserNotifications.AnyAsync(n => n.UserId == draft.UserId && n.Kind == draft.Kind && n.DedupeKey == draft.DedupeKey, cancellationToken);
}
