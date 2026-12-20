using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Notifications;
using Snugshelf.Core.Catalogue;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The notification kind registry with addon kinds (D168, ADDONS.md 3): the core kinds of <see cref="NotificationKinds.Core"/>,
/// then <c>&lt;addonId&gt;:&lt;name&gt;</c> of every addon <see cref="IAddonAvailability"/> counts for
/// <c>notificationKinds</c>, by addon id and registration order; asked per call, so a disabled addon's kinds drop out
/// without a restart and come back when it is enabled. Also the display of those kinds: each call of the addon's
/// <see cref="IAddonNotificationDetails"/> runs inside <see cref="AddonFailureGuard"/>; a failure lists the rows without
/// details (the host's generic line).
/// </summary>
public sealed class AddonNotificationKinds(AddonRegistry registry, IAddonAvailability availability, AddonFailureGuard guard)
    : INotificationKinds, INotificationKindDetails
{
    public async Task<IReadOnlyList<string>> RegisteredAsync(CancellationToken cancellationToken)
    {
        var available = (await availability.ForAsync(AddonContributes.NotificationKinds, cancellationToken).ConfigureAwait(false))
            .ToHashSet(StringComparer.Ordinal);
        return
        [
            .. NotificationKinds.Core,
            .. registry.Addons.Where(addon => available.Contains(addon.Id)).OrderBy(addon => addon.Id, StringComparer.Ordinal)
                .SelectMany(addon => addon.Contributions.NotificationKinds.Select(kind => addon.Prefixed(kind.Name))),
        ];
    }

    public bool Handles(string kind) => Find(kind) is not null;

    public async Task<IReadOnlyDictionary<Guid, NotificationDetail>> ResolveAsync(string kind, ItemViewer viewer, string language,
        IReadOnlyList<UserNotification> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        ArgumentNullException.ThrowIfNull(rows);
        if (Find(kind) is not { } found)
            throw new ArgumentException($"'{kind}' is no addon notification kind.", nameof(kind));
        var (addon, registration) = found;
        IReadOnlyDictionary<Guid, NotificationDetail> resolved = new Dictionary<Guid, NotificationDetail>();
        var ok = await guard.RunAsync(addon.Id, $"notification kind {registration.Name}", async () =>
        {
            await using var scope = addon.Services.CreateAsyncScope();
            var details = (IAddonNotificationDetails)scope.ServiceProvider.GetRequiredService(registration.DetailsType);
            var answer = await details.ResolveAsync(new AddonViewer(viewer.UserId, viewer.IsAdmin), language,
                [.. rows.Select(r => Row(registration.Name, r))], cancellationToken).ConfigureAwait(false) ?? new Dictionary<Guid, AddonNotificationDetail>();
            resolved = rows.Where(r => answer.TryGetValue(r.Id, out var d) && d is not null)
                .ToDictionary(r => r.Id, r => Detail(answer[r.Id]));
        }, cancellationToken).ConfigureAwait(false);
        return ok ? resolved : rows.ToDictionary(r => r.Id, _ => new NotificationDetail(null, new Dictionary<string, string>(StringComparer.Ordinal)));
    }

    private (LoadedAddon Addon, AddonNotificationKindRegistration Registration)? Find(string kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        var colon = kind.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || registry.Find(kind[..colon]) is not { } addon)
            return null;
        var name = kind[(colon + 1)..];
        return addon.Contributions.NotificationKinds.FirstOrDefault(k => k.Name == name) is { } registration ? (addon, registration) : null;
    }

    private static AddonNotificationRow Row(string localKind, UserNotification row) => new(
        row.Id, localKind, Payload(row.PayloadJson), row.CreatedAt, row.TargetItemId, row.TargetLibraryId, Catalogue(row));

    private static AddonCatalogueTarget? Catalogue(UserNotification row) =>
        row.TargetKind is { } kind && CatalogueId.FromStoredOrNull(row.TargetCatalogueProvider, row.TargetCatalogueKey) is { } id
            ? new AddonCatalogueTarget(kind == DiscoverKind.Show ? KindContent.Series : KindContent.Movie, id.ToString())
            : null;

    private static JsonObject Payload(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static NotificationDetail Detail(AddonNotificationDetail detail) =>
        new(detail.Title, new Dictionary<string, string>(detail.Details, StringComparer.Ordinal), detail.Text);
}
