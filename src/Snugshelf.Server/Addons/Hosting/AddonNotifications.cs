using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Notifications;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// <see cref="IAddonNotifications"/> of one addon (contract 1.3.0): refuses a kind the addon did not register and publishes
/// the draft through the core <see cref="INotificationPublisher"/> as <c>&lt;addonId&gt;:&lt;kind&gt;</c> (switches,
/// dedupe and the client event as for core kinds; a kind of an addon disabled since the start is refused there).
/// </summary>
public sealed class AddonNotifications(AddonContext context, AddonContributions contributions, INotificationPublisher publisher) : IAddonNotifications
{
    public Task<bool> PublishAsync(AddonNotificationDraft draft, CancellationToken cancellationToken)
    {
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
}
