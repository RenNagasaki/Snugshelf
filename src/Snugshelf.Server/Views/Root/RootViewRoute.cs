using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Views;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Data;
using Snugshelf.Data.Notifications;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Appearance;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Localization;
using Snugshelf.Server.Users;
using Snugshelf.Server.Views.Engine;
using Snugshelf.Server.Views.Engine.Blocks;
using Snugshelf.Server.Views.Resolution;

namespace Snugshelf.Server.Views.Root;

/// <summary>
/// <c>root</c> (VIEWS.md 8.1): the section <c>navigation</c> with For you, Discover (only with a catalogue provider),
/// Live TV (only when the user sees or may create a channel), one entry per visible library with views (no clip libraries), Watchlist, Favorites,
/// Playlists, Search and Notifications (badge with the unread count), ordered by <c>User.SidebarOrder</c> with missing
/// entries appended in this default order and unknown keys ignored; then the section <c>foot</c> with Settings, About
/// and Administration (admin content). The navigation entries of available addons (<c>addon:&lt;addonId&gt;:&lt;key&gt;</c>,
/// to <c>addon/&lt;addonId&gt;/&lt;route&gt;</c>) follow the core entries in the default order, by addon id and
/// registration order; an entry that fails, is late or answers <c>null</c> is left out, and while a loaded addon
/// contributes entries the section is also stale on <c>addons-changed</c>. Every entry is a <c>button</c> with the prop
/// <c>key</c> and a <c>navigate</c>. Sources: <c>listLibraries</c>, <c>getOwnUser</c> (<c>sidebarOrder</c>),
/// <c>listNotifications</c> (unread count).
/// </summary>
public sealed class RootViewRoute(
    IDbContextFactory<SnugshelfDbContext> contexts,
    LibraryService libraries,
    NotificationService notifications,
    ViewFeatures features,
    AppearanceService appearance,
    IServerTexts texts,
    IItemKinds kinds,
    ViewDispatch dispatch) : IViewRoute
{
    public const string Route = "root";

    /// <summary>The fixed keys of the built-in entries (library entries are <c>library:&lt;id&gt;</c>).</summary>
    public static IReadOnlyList<string> Keys { get; } =
        ["home", "discover", "livetv", "watchlist", "favorites", "playlists", "search", "notifications", "settings", "about", "admin"];

    public const string NavigationSection = "navigation";
    public const string FootSection = "foot";

    public string Pattern => Route;

    public async Task<ViewDocument?> BuildAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var language = request.Language;
        string Text(string key) => texts.Format(language, key);

        var entries = new List<Entry> { new("home", "home", Text(TextKeys.ViewRootHome)) };
        if (await features.CatalogueAsync(cancellationToken).ConfigureAwait(false))
            entries.Add(new("discover", "discover", Text(TextKeys.ViewRootDiscover)));
        if (await features.LiveTvAsync(request.Viewer, cancellationToken).ConfigureAwait(false))
            entries.Add(new("livetv", "livetv", Text(TextKeys.ViewRootLiveTv)));
        foreach (var library in (await libraries.ListAsync(request.UserId, request.IsAdmin, cancellationToken).ConfigureAwait(false)).Where(l => LibraryPages.Has(l.Type, kinds)))
            entries.Add(new($"library:{library.Id}", $"library/{library.Id}", library.Name));
        entries.Add(new("watchlist", "watchlist", Text(TextKeys.ViewRootWatchlist)));
        entries.Add(new("favorites", "favorites", Text(TextKeys.ViewRootFavorites), "heart"));
        entries.Add(new("playlists", "playlists", Text(TextKeys.ViewRootPlaylists)));
        entries.Add(new("search", "search", Text(TextKeys.ViewSearch), "search"));
        var unread = (await notifications.ListAsync(request.Viewer, null, 1, cancellationToken).ConfigureAwait(false))?.Unread ?? 0;
        entries.Add(new("notifications", "notifications", Text(TextKeys.ViewRootNotifications), "bell", unread,
            unread > 0 ? texts.Format(language, TextKeys.ViewRootNotificationsUnread, new Dictionary<string, object?> { ["count"] = unread, ["n"] = unread }) : null));
        entries.AddRange(await AddonEntriesAsync(request, cancellationToken).ConfigureAwait(false));

        var order = await SidebarOrderAsync(request.UserId, cancellationToken).ConfigureAwait(false);
        var navigation = ViewBlocks.Section(
            NavigationSection,
            Navigation(Ordered(entries, order)),
            staleOn: dispatch.Views.AnyAddon(AddonContributes.Navigation)
                ? [ClientEventTypes.SidebarOrder, ClientEventTypes.Notification, ClientEventTypes.LibraryChanged, ClientEventTypes.UserLanguage, ClientEventTypes.AddonsChanged]
                : [ClientEventTypes.SidebarOrder, ClientEventTypes.Notification, ClientEventTypes.LibraryChanged, ClientEventTypes.UserLanguage]);
        var foot = ViewBlocks.Section(
            FootSection,
            Navigation(
            [
                new("settings", "settings", Text(TextKeys.ViewRootSettings), "settings"),
                new("about", "about", Text(TextKeys.ViewRootAbout), "info"),
                new("admin", "admin", Text(TextKeys.ViewRootAdmin), "lock", AdminOnly: true),
            ]),
            staleOn: [ClientEventTypes.UserLanguage]);

        var title = (await appearance.GetAsync(cancellationToken).ConfigureAwait(false)).ServerName ?? "Snugshelf";
        return request.Document(title, ViewKind.Page, [navigation, foot]);
    }

    private async Task<IReadOnlyList<Entry>> AddonEntriesAsync(ViewRequest request, CancellationToken cancellationToken)
    {
        var addons = await request.Addons.GetAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<Entry>();
        foreach (var (key, contribution) in dispatch.Views.NavigationEntries(addons))
        {
            var entryRequest = dispatch.Request(request, request);
            var built = await dispatch.Views.InvokeAsync(contribution, (c, token) => c.BuildNavigationEntryAsync(entryRequest, token), cancellationToken)
                .ConfigureAwait(false);
            if (built.Value is { } entry)
            {
                // Only icons of the view vocabulary: the resolver would drop any other in every catalogue.
                var icon = ViewIcons.Contains(entry.Icon) ? entry.Icon : null;
                entries.Add(new(key, AddonContributionValidator.RoutePattern(contribution.AddonId!, entry.Route), entry.Label, icon, entry.Badge));
            }
        }
        return entries;
    }

    /// <summary>Stored keys first in their order (unknown ones skipped), then every other entry in default order.</summary>
    internal static IReadOnlyList<Entry> Ordered(IReadOnlyList<Entry> entries, IReadOnlyList<string> order)
    {
        var byKey = entries.ToDictionary(e => e.Key, StringComparer.Ordinal);
        var first = order.Distinct(StringComparer.Ordinal).Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
        return [.. first, .. entries.Where(e => !first.Contains(e))];
    }

    private async Task<IReadOnlyList<string>> SidebarOrderAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stored = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.SidebarOrder).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return SidebarOrderRules.Read(stored);
    }

    private static Block Navigation(IEnumerable<Entry> entries) =>
        new() { Type = "navigation", V = 1, Children = [.. entries.Select(Button)] };

    private static Block Button(Entry entry)
    {
        var extra = entry.Badge > 0
            ? ValueMap.Of(("key", entry.Key), ("badge", entry.Badge))
            : ValueMap.Of(("key", entry.Key));
        var button = ViewBlocks.Button(entry.Label, new NavigateAction { Route = entry.Route }, icon: entry.Icon, extra: extra);
        if (entry.A11yLabel is not null)
            button = button with { A11y = new BlockA11y { Label = entry.A11yLabel } };
        return entry.AdminOnly ? button.AdminOnly() : button;
    }

    internal sealed record Entry(string Key, string Route, string Label, string? Icon = null, int Badge = 0, string? A11yLabel = null, bool AdminOnly = false);
}
