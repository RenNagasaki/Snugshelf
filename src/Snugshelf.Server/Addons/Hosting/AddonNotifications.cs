using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;
using Snugshelf.Data;
using Snugshelf.Data.Notifications;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IAddonNotifications"/> of one addon (contract 1.3.0): refuses a kind the addon did not register and publishes
/// the draft through the core <see cref="INotificationPublisher"/> as <c>&lt;addonId&gt;:&lt;kind&gt;</c> (switches,
/// dedupe and the client event as for core kinds; a kind of an addon disabled since the start is refused there). Bound to a
/// transaction it never publishes, because the client event may only follow the commit.
/// </summary>
public sealed class AddonNotifications(AddonContext context, AddonContributions contributions, INotificationPublisher publisher, AddonDbAccess access)
    : IAddonNotifications
{
    /// <summary>The notifications of the same addon on <paramref name="db"/> and its transaction, until <paramref name="gate"/> closes.</summary>
    public AddonNotifications Bind(SnugshelfDbContext db, AddonBoundGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        return new AddonNotifications(context, contributions, publisher, AddonDbAccess.Bound(db, gate));
    }

    public Task<bool> PublishAsync(AddonNotificationDraft draft, CancellationToken cancellationToken)
    {
        if (access.IsBound)
            throw new InvalidOperationException("Notifications cannot be published inside a transaction; publish after the commit.");
        access.ThrowIfWriteRefused();
        ArgumentNullException.ThrowIfNull(draft);
        if (!contributions.NotificationKinds.Any(k => k.Name == draft.Kind))
            throw new ArgumentException($"Notification kind '{draft.Kind}' is not registered by addon {context.Id}.", nameof(draft));
        var catalogue = draft.TargetCatalogue is { } target
            ? CatalogueId.TryParse(target.CatalogueId, out var id)
                ? id
                : throw new ArgumentException($"Catalogue id '{target.CatalogueId}' is invalid.", nameof(draft))
            : (CatalogueId?)null;
        return publisher.PublishAsync(new NotificationDraft(
            draft.UserId,
            context.Id + ":" + draft.Kind,
            draft.DedupeKey,
            draft.Payload,
            draft.TargetItemId,
            draft.TargetLibraryId,
            draft.TargetCatalogue is { } content ? (content.Content == KindContent.Series ? DiscoverKind.Show : DiscoverKind.Movie) : null,
            catalogue), cancellationToken);
    }

    public async Task<AddonNotificationPage> ListAsync(string kind, Guid? afterId = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        var stored = Registered(kind);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, IAddonNotifications.MaxPageSize);
        var rows = await access.ReadAsync(db => AddonNotificationRows.ListAsync(db, stored, afterId, limit + 1, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var entries = rows.Take(limit).Select(r => new AddonNotificationEntry(r.Id, r.UserId, r.DedupeKey, r.CreatedAt)).ToList();
        return new AddonNotificationPage(entries, rows.Count > limit ? entries[^1].Id : null);
    }

    public async Task<int> DeleteAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ids.Count, IAddonNotifications.MaxPageSize, nameof(ids));
        return await access.WriteAsync(db => AddonNotificationRows.DeleteAsync(db, context.Id, ids, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DeleteForUserAsync(Guid userId, string kind, CancellationToken cancellationToken = default)
    {
        access.ThrowIfWriteRefused();
        var stored = Registered(kind);
        return await access.WriteAsync(db => AddonNotificationRows.DeleteForUserAsync(db, userId, stored, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private string Registered(string kind) => contributions.NotificationKinds.Any(k => k.Name == kind)
        ? context.Id + ":" + kind
        : throw new ArgumentException($"Notification kind '{kind}' is not registered by addon {context.Id}.", nameof(kind));
}
