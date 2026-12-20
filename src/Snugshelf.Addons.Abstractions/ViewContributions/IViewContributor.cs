using Snugshelf.Addons.Abstractions.Views;

namespace Snugshelf.Addons.Abstractions.ViewContributions;

/// <summary>
/// Builds view content (contract 1.3.0, ADDONS.md 5.1 and 5.2) with the document model of <c>Views</c>; the host resolves
/// fallbacks, store policy and capabilities, guards every URL and limits each call to 5 seconds. Registered through the
/// builder and resolved from the addon's provider in a scope per call:
/// <list type="bullet">
/// <item><c>AddViewRoute</c>, <c>AddItemView</c>, <c>AddLibraryView</c>, <c>AddLibraryTab</c>, <c>AddSettingsTab</c>:
/// <see cref="BuildAsync"/> builds the document (its title is the tab label of a library or settings tab), and
/// <see cref="BuildSectionAsync"/> one of its sections again;</item>
/// <item><c>AddSlotSection</c>: <see cref="BuildSectionAsync"/> with <see cref="AddonViewRequest.Slot"/> set and the
/// registered name as section id builds the section for the slot (the host sets its id to
/// <c>&lt;addonId&gt;:&lt;name&gt;</c>); <c>null</c> leaves it out;</item>
/// <item><c>AddNavigationEntry</c>: <see cref="BuildNavigationEntryAsync"/>.</item>
/// </list>
/// A <c>call</c>, <c>submit</c> or <c>source</c> URL may name a documented host operation or a named endpoint of the same
/// addon; anything else is removed by the host.
/// </summary>
public interface IViewContributor
{
    /// <summary>The document, or <c>null</c> for 404 <c>view.not_found</c> (also for a resource the viewer may not see).</summary>
    Task<ViewDocument?> BuildAsync(AddonViewRequest request, CancellationToken cancellationToken);

    /// <summary>One section by id. Default: build the whole document and take the section by id.</summary>
    async Task<ViewSection?> BuildSectionAsync(AddonViewRequest request, string sectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var document = await BuildAsync(request, cancellationToken).ConfigureAwait(false);
        return document?.Sections.FirstOrDefault(s => string.Equals(s.Id, sectionId, StringComparison.Ordinal));
    }

    /// <summary>The root navigation entry; <c>null</c> hides it for this request. Default: none.</summary>
    Task<AddonNavigationEntry?> BuildNavigationEntryAsync(AddonViewRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<AddonNavigationEntry?>(null);
}

/// <summary>
/// A root navigation entry of an addon (VIEWS.md 8.1). The host keys it <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>, orders it
/// by the user's sidebar order and sends the client to <c>addon/&lt;addonId&gt;/&lt;route&gt;</c>.
/// </summary>
public sealed record AddonNavigationEntry
{
    /// <param name="label">The localized label.</param>
    /// <param name="route">The target route relative to <c>addon/&lt;addonId&gt;/</c>, one of the addon's routes.</param>
    /// <param name="icon">An icon name of VIEWS.md 6.5, or <c>null</c>.</param>
    /// <param name="badge">A count shown on the entry, 0 for none.</param>
    public AddonNavigationEntry(string label, string route, string? icon = null, int badge = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        if (route.StartsWith('/') || route.EndsWith('/'))
            throw new ArgumentException("A navigation route is relative and has no leading or trailing '/'.", nameof(route));
        ArgumentOutOfRangeException.ThrowIfNegative(badge);
        Label = label;
        Route = route;
        Icon = icon;
        Badge = badge;
    }

    public string Label { get; }

    public string Route { get; }

    public string? Icon { get; }

    public int Badge { get; }
}

/// <summary>The slots an addon adds sections to with <c>AddSlotSection</c> (ADDONS.md 5.1).</summary>
public static class ViewSlots
{
    /// <summary><c>item/{id}</c> below the detail header.</summary>
    public const string ItemAfterHeader = "item.after-header";

    /// <summary><c>item/{id}</c> below the actions.</summary>
    public const string ItemAfterActions = "item.after-actions";

    /// <summary><c>item/{id}</c> below the children list.</summary>
    public const string ItemAfterChildren = "item.after-children";

    /// <summary><c>item/{id}</c> at the end.</summary>
    public const string ItemEnd = "item.end";

    /// <summary>A result section of <c>search</c> (for the addon's kinds).</summary>
    public const string SearchResults = "search.results";

    public static IReadOnlyList<string> All { get; } = [ItemAfterHeader, ItemAfterActions, ItemAfterChildren, ItemEnd, SearchResults];

    public static bool IsKnown(string? slot) => slot is not null && All.Contains(slot, StringComparer.Ordinal);
}
