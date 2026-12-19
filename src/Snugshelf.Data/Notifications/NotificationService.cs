using System.Buffers.Binary;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Items;
using Snugshelf.Data.Social;

namespace Snugshelf.Data.Notifications;

/// <summary>The target columns of an entry; a client opens the item, else the Discover title, else the library.</summary>
public sealed record NotificationTargetView(Guid? ItemId, Guid? LibraryId, DiscoverKind? Kind, CatalogueId? CatalogueId);

/// <summary>One entry of the notification box. <see cref="Details"/> holds the kind's strings (<see cref="NotificationDetailKeys"/>).</summary>
public sealed record NotificationView(
    Guid Id,
    string Kind,
    DateTimeOffset CreatedAt,
    bool Read,
    string? Title,
    NotificationTargetView Target,
    IReadOnlyDictionary<string, string> Details);

/// <summary>A page newest first; <see cref="NextBefore"/> <c>null</c> = last page. <see cref="Unread"/> counts every visible unread entry.</summary>
public sealed record NotificationPage(IReadOnlyList<NotificationView> Items, int Unread, string? NextBefore);

/// <summary>The stored switches: <see cref="Off"/> the kinds switched off, <see cref="Kinds"/> every kind there is.</summary>
public sealed record NotificationPrefsView(IReadOnlyList<string> Off, IReadOnlyList<string> Kinds);

/// <summary>
/// Reading and changing the own notification box (D155). Every query starts at <see cref="Visible"/>: a target item
/// outside <c>VisibleItemsFor(viewer)</c>, a target library without access or being deleted, or a Discover target above
/// the viewer's age limit is neither listed nor counted; tombstones (<see cref="UserNotification.DeletedAt"/>) never are.
/// Recommendations from users the viewer blocked are hidden the same way (<see cref="SocialBlocks.HideBlockedAsync"/>).
/// Changes publish <c>notification</c> after the commit, prefs <c>notification-prefs</c>.
/// </summary>
public sealed class NotificationService(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IEnumerable<INotificationDetailSource> sources,
    IEventBus events,
    TimeProvider time)
{
    public const int DefaultLimit = 30;

    public const int MaxLimit = 100;

    private readonly Dictionary<string, INotificationDetailSource> _sources = sources.ToDictionary(s => s.Kind, StringComparer.Ordinal);

    /// <summary>The viewer's entries that pass the visibility rule, tombstones excluded.</summary>
    public static IQueryable<UserNotification> Visible(SnugshelfDbContext db, ItemViewer viewer)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(viewer);
        var items = db.VisibleItemsFor(viewer);
        var rows = db.UserNotifications.AsNoTracking().Where(n => n.UserId == viewer.UserId && n.DeletedAt == null)
            .Where(n => n.TargetItemId == null || items.Any(i => i.Id == n.TargetItemId))
            .Where(n => n.TargetLibraryId == null || db.Libraries.Any(l => l.Id == n.TargetLibraryId && l.DeletingAt == null));
        if (!viewer.IsAdmin)
        {
            var libraries = viewer.LibraryIds.ToList();
            rows = rows.Where(n => n.TargetLibraryId == null || libraries.Contains(n.TargetLibraryId.Value));
        }
        if (viewer.MaxAge is not { } max)
            return rows;
        return viewer.UnratedPolicy == UnratedPolicy.Show
            ? rows.Where(n => n.TargetItemId != null || n.TargetCatalogueKey == null || n.TargetAgeRating == null || n.TargetAgeRating <= max)
            : rows.Where(n => n.TargetItemId != null || n.TargetCatalogueKey == null || (n.TargetAgeRating != null && n.TargetAgeRating <= max));
    }

    /// <summary><c>null</c> = <paramref name="before"/> is not a cursor of this list.</summary>
    public async Task<NotificationPage?> ListAsync(ItemViewer viewer, string? before, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MaxLimit);
        NotificationCursor? cursor = null;
        if (before is { Length: > 0 })
        {
            cursor = NotificationCursor.Decode(before);
            if (cursor is null)
                return null;
        }
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var visible = await SocialBlocks.HideBlockedAsync(Visible(db, viewer), db, viewer.UserId, cancellationToken).ConfigureAwait(false);
        var unread = await visible.CountAsync(n => n.ReadAt == null, cancellationToken).ConfigureAwait(false);
        var page = visible;
        if (cursor is { } c)
        {
            var at = c.CreatedAt;
            var id = c.Id;
            page = page.Where(n => n.CreatedAt < at || (n.CreatedAt == at && n.Id.CompareTo(id) < 0));
        }
        var rows = await page.OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(limit + 1)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        string? next = null;
        if (rows.Count > limit)
        {
            rows.RemoveAt(limit);
            next = new NotificationCursor(rows[^1].CreatedAt, rows[^1].Id).Encode();
        }

        var details = new Dictionary<Guid, NotificationDetail>();
        var dropped = new HashSet<Guid>();
        foreach (var group in rows.GroupBy(r => r.Kind, StringComparer.Ordinal))
        {
            var list = group.ToList();
            if (!_sources.TryGetValue(group.Key, out var source))
            {
                foreach (var row in list)
                    details[row.Id] = new NotificationDetail(null, NotificationPayload.Strings(NotificationPayload.Parse(row.PayloadJson)));
                continue;
            }
            var resolved = await source.ResolveAsync(db, viewer, list, cancellationToken).ConfigureAwait(false);
            foreach (var row in list)
            {
                if (resolved.TryGetValue(row.Id, out var detail))
                    details[row.Id] = detail;
                else
                    dropped.Add(row.Id);
            }
        }
        var views = rows.Where(r => !dropped.Contains(r.Id)).Select(r => new NotificationView(
            r.Id, r.Kind, r.CreatedAt, r.ReadAt != null, details[r.Id].Title,
            new NotificationTargetView(r.TargetItemId, r.TargetLibraryId, r.TargetKind, CatalogueId.FromStoredOrNull(r.TargetCatalogueProvider, r.TargetCatalogueKey)), details[r.Id].Details)).ToList();
        return new NotificationPage(views, unread, next);
    }

    /// <summary>Marks one own entry read. <c>false</c> = unknown, foreign or deleted.</summary>
    public async Task<bool> MarkReadAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.UserNotifications.AnyAsync(n => n.Id == id && n.UserId == userId && n.DeletedAt == null, cancellationToken).ConfigureAwait(false))
            return false;
        var now = Now();
        var changed = await db.UserNotifications.Where(n => n.Id == id && n.UserId == userId && n.DeletedAt == null && n.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken).ConfigureAwait(false);
        if (changed > 0)
            events.Publish(new NotificationClientEvent(userId, NotificationClientEvent.Read, id));
        return true;
    }

    /// <summary>Marks every own unread entry read; the event follows only when something changed.</summary>
    public async Task<int> MarkAllReadAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = Now();
        var changed = await db.UserNotifications.Where(n => n.UserId == userId && n.DeletedAt == null && n.ReadAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now), cancellationToken).ConfigureAwait(false);
        if (changed > 0)
            events.Publish(new NotificationClientEvent(userId, NotificationClientEvent.ReadAll, null));
        return changed;
    }

    /// <summary>
    /// Turns one own entry into a tombstone, so the same event never creates it again. <c>false</c> = unknown, foreign or
    /// already deleted.
    /// </summary>
    public async Task<bool> DeleteAsync(Guid userId, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var now = Now();
        var changed = await db.UserNotifications.Where(n => n.Id == id && n.UserId == userId && n.DeletedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.DeletedAt, now), cancellationToken).ConfigureAwait(false);
        if (changed == 0)
            return false;
        events.Publish(new NotificationClientEvent(userId, NotificationClientEvent.Deleted, id));
        return true;
    }

    /// <summary><c>null</c> = no such (non-system) user.</summary>
    public async Task<NotificationPrefsView?> GetPrefsAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId && !u.IsSystem).Select(u => new { u.NotificationPrefs })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return user is null ? null : View(NotificationPrefsJson.Off(user.NotificationPrefs));
    }

    /// <summary>The error text of an invalid list, else <c>null</c>: every entry one of <see cref="NotificationKinds.All"/>, no duplicates.</summary>
    public static string? Validate(IReadOnlyList<string?>? off)
    {
        if (off is null)
            return "off is required.";
        foreach (var kind in off)
        {
            if (kind is null || !NotificationKinds.All.Contains(kind))
                return $"Unknown notification kind '{kind}'.";
        }
        return off.Distinct(StringComparer.Ordinal).Count() != off.Count ? "off holds a kind twice." : null;
    }

    /// <summary>
    /// Replaces the own switches (validate first with <see cref="Validate"/>). <c>null</c> = no such active user. After the
    /// commit <c>notification-prefs</c> carries the stored list to the user's other clients.
    /// </summary>
    public async Task<NotificationPrefsView?> SetPrefsAsync(Guid userId, IReadOnlyList<string> off, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(off);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && !u.IsSystem && !u.Disabled, cancellationToken).ConfigureAwait(false);
        if (user is null)
            return null;
        user.NotificationPrefs = NotificationPrefsJson.Serialize(off);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var view = View(NotificationPrefsJson.Off(user.NotificationPrefs));
        events.Publish(new NotificationPrefsClientEvent(userId, view.Off));
        return view;
    }

    private static NotificationPrefsView View(IReadOnlySet<string> off) =>
        new([.. NotificationKinds.All.Where(off.Contains)], NotificationKinds.All);

    private DateTimeOffset Now() => SnugshelfDbContext.TruncateToMicroseconds(time.GetUtcNow());
}

/// <summary>Opaque cursor of the list: UTC ticks of <c>CreatedAt</c> and the id of the last row, Base64Url.</summary>
public sealed record NotificationCursor(DateTimeOffset CreatedAt, Guid Id)
{
    public string Encode()
    {
        var bytes = new byte[24];
        BinaryPrimitives.WriteInt64BigEndian(bytes, CreatedAt.UtcTicks);
        Id.TryWriteBytes(bytes.AsSpan(8));
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static NotificationCursor? Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length != 32)
            return null;
        var padded = text.Replace('-', '+').Replace('_', '/');
        var bytes = new byte[24];
        if (!Convert.TryFromBase64String(padded, bytes, out var written) || written != 24)
            return null;
        var ticks = BinaryPrimitives.ReadInt64BigEndian(bytes);
        if (ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks)
            return null;
        return new NotificationCursor(new DateTimeOffset(ticks, TimeSpan.Zero), new Guid(bytes.AsSpan(8)));
    }
}
