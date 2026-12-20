using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Core.Libraries;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Views.Engine;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>A built-in <c>item/{id}</c> contribution for <see cref="Kinds"/>; <see cref="ContributorType"/> is a host singleton.</summary>
public sealed record BuiltInItemView(IReadOnlyList<string> Kinds, Type ContributorType);

/// <summary>A built-in <c>library/{id}</c> contribution (with its sub-routes) for the built-in types <see cref="Covers"/> accepts.</summary>
public sealed record BuiltInLibraryView(Func<ILibraryTypeHandler, bool> Covers, Type ContributorType);

/// <summary>A built-in settings tab at <c>settings/&lt;key&gt;</c> (decision 3: names stay); <see cref="ContributorType"/> is a host singleton.</summary>
public sealed record BuiltInSettingsTab(string Key, Type ContributorType);

/// <summary>One view contribution: <see cref="AddonId"/> <c>null</c> for a built-in one; <see cref="What"/> names it in logs and notices.</summary>
public sealed record ViewContribution(string? AddonId, Type ContributorType, string What);

/// <summary>A contribution's answer: <see cref="Failed"/> when the addon threw or took longer than <see cref="ContractViews.Timeout"/>.</summary>
public readonly record struct ContributionResult<T>(T? Value, bool Failed);

/// <summary>
/// Every view contribution of contract 1.3.0 (D168 (2), (5)), built-in and addon: item views by kind, library views
/// and tabs by library type, addon routes (<c>addon/&lt;addonId&gt;/...</c>, settings tabs included), slot sections,
/// navigation entries and settings tabs. Built-in contributions come first, then the addons by id and registration
/// order; an addon counts only when the request's <see cref="AddonAvailabilitySnapshot"/> has it for the key its
/// contribution belongs to (item views, library views and tabs: <c>libraryTypes</c>). <see cref="InvokeAsync"/> runs
/// addon code in <see cref="AddonFailureGuard"/> with a 5-second limit and a scope of the addon's provider per call.
/// </summary>
public sealed class ContractViews(
    AddonRegistry registry,
    IServiceProvider services,
    IEnumerable<BuiltInItemView> builtInItemViews,
    IEnumerable<BuiltInLibraryView> builtInLibraryViews,
    IEnumerable<BuiltInSettingsTab> builtInSettingsTabs,
    AddonFailureGuard guard,
    TimeProvider time)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Every <c>contributes</c> key a view request may ask the availability for.</summary>
    public static IReadOnlyList<string> Keys { get; } =
        [AddonContributes.LibraryTypes, AddonContributes.Routes, AddonContributes.Slots, AddonContributes.Navigation, AddonContributes.SettingsTabs];

    private readonly IReadOnlyList<BuiltInItemView> _itemViews = [.. builtInItemViews];
    private readonly IReadOnlyList<BuiltInLibraryView> _libraryViews = [.. builtInLibraryViews];
    private readonly IReadOnlyList<BuiltInSettingsTab> _settingsTabs = [.. builtInSettingsTabs];

    /// <summary>The built-in settings tabs in registration order.</summary>
    public IReadOnlyList<BuiltInSettingsTab> BuiltInSettingsTabs => _settingsTabs;

    /// <summary>Whether any loaded addon (enabled or not) lists <paramref name="key"/>: such a view carries <c>addons-changed</c> in <c>staleOn</c>.</summary>
    public bool AnyAddon(string key) => registry.Addons.Any(a => a.Manifest.Contributed(key).Count > 0);

    /// <summary>The contribution answering <c>item/{id}</c> for <paramref name="kind"/>, <c>null</c> for the core default.</summary>
    public ViewContribution? ItemView(string kind, AddonAvailabilitySnapshot addons)
    {
        ArgumentNullException.ThrowIfNull(addons);
        if (_itemViews.FirstOrDefault(v => v.Kinds.Contains(kind, StringComparer.Ordinal)) is { } builtIn)
            return new ViewContribution(null, builtIn.ContributorType, $"item view of {kind}");
        foreach (var addon in Available(addons, AddonContributes.LibraryTypes))
        {
            if (addon.Contributions.ItemViews.FirstOrDefault(v => v.Kinds.Contains(kind, StringComparer.Ordinal)) is { } view)
                return new ViewContribution(addon.Id, view.ContributorType, $"item view of {kind}");
        }
        return null;
    }

    /// <summary>The contribution answering <c>library/{id}</c> of <paramref name="type"/>, <c>null</c> for the core default.</summary>
    public ViewContribution? LibraryView(ILibraryTypeHandler type, AddonAvailabilitySnapshot addons)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(addons);
        if (type.AddonId is null)
        {
            return _libraryViews.FirstOrDefault(v => v.Covers(type)) is { } builtIn
                ? new ViewContribution(null, builtIn.ContributorType, $"library view of {type.LibraryType}")
                : null;
        }
        return Owner(type, addons)?.Contributions.LibraryViews.FirstOrDefault(v => v.LibraryType == type.LibraryType) is { } view
            ? new ViewContribution(type.AddonId, view.ContributorType, $"library view of {type.LibraryType}")
            : null;
    }

    /// <summary>The tabs of libraries of <paramref name="type"/> (its addon's, in registration order).</summary>
    public IReadOnlyList<(string Key, ViewContribution Contribution)> LibraryTabs(ILibraryTypeHandler type, AddonAvailabilitySnapshot addons)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Owner(type, addons) is { } addon
            ? [.. addon.Contributions.LibraryTabs.Where(t => t.LibraryType == type.LibraryType)
                .Select(t => (t.Key, new ViewContribution(addon.Id, t.ContributorType, $"library tab {t.Key}")))]
            : [];
    }

    /// <summary>
    /// The addon route matching <paramref name="path"/> (the segments after <c>addon/&lt;addonId&gt;/</c>): its routes and
    /// its settings tabs (<c>settings/&lt;key&gt;</c>, with the tab key set), with the pattern's values.
    /// </summary>
    public (ViewContribution Contribution, IReadOnlyDictionary<string, string> Values, string? SettingsTab)? Route(
        string addonId, IReadOnlyList<string> path, AddonAvailabilitySnapshot addons)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(addons);
        if (registry.Find(addonId) is not { } addon)
            return null;
        var routes = addons.Has(addonId, AddonContributes.Routes)
            ? addon.Contributions.ViewRoutes.Select(r => (r.Pattern, r.ContributorType, Tab: (string?)null))
            : [];
        var tabs = addons.Has(addonId, AddonContributes.SettingsTabs)
            ? addon.Contributions.SettingsTabs.Select(t => (Pattern: AddonContributionValidator.SettingsTabRoute(t.Key), t.ContributorType, Tab: (string?)t.Key))
            : [];
        var candidates = routes.Concat(tabs).Select(r => (Parsed: new ViewRoutePattern(r.Pattern), r.ContributorType, r.Tab, r.Pattern))
            .OrderByDescending(r => r.Parsed.LiteralCount).ThenBy(r => r.Parsed.HasCatchAll);
        foreach (var (parsed, type, tab, pattern) in candidates)
        {
            if (parsed.Match(path) is { } values)
                return (new ViewContribution(addonId, type, tab is null ? $"view route {pattern}" : $"settings tab {tab}"), values, tab);
        }
        return null;
    }

    /// <summary>The sections of <paramref name="slot"/>: by addon id, then registration order; <c>Name</c> is the registered name.</summary>
    public IReadOnlyList<(string Name, ViewContribution Contribution)> SlotSections(string slot, AddonAvailabilitySnapshot addons) =>
        [.. Available(addons, AddonContributes.Slots).SelectMany(a => a.Contributions.SlotSections.Where(s => s.Slot == slot)
            .Select(s => (s.Name, new ViewContribution(a.Id, s.ContributorType, $"slot section {s}"))))];

    /// <summary>The root navigation entries with their key <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>: by addon id, then registration order.</summary>
    public IReadOnlyList<(string Key, ViewContribution Contribution)> NavigationEntries(AddonAvailabilitySnapshot addons) =>
        [.. Available(addons, AddonContributes.Navigation).SelectMany(a => a.Contributions.NavigationEntries
            .Select(n => (AddonContributionValidator.ViewKey(a.Id, n.Key), new ViewContribution(a.Id, n.ContributorType, $"navigation entry {n.Key}"))))];

    /// <summary>The addon settings tabs: by addon id, then registration order, with their key <c>addon:&lt;addonId&gt;:&lt;key&gt;</c> and route.</summary>
    public IReadOnlyList<(string Key, string Route, ViewContribution Contribution)> AddonSettingsTabs(AddonAvailabilitySnapshot addons) =>
        [.. Available(addons, AddonContributes.SettingsTabs).SelectMany(a => a.Contributions.SettingsTabs
            .Select(t => (AddonContributionValidator.ViewKey(a.Id, t.Key),
                AddonContributionValidator.RoutePattern(a.Id, AddonContributionValidator.SettingsTabRoute(t.Key)),
                new ViewContribution(a.Id, t.ContributorType, $"settings tab {t.Key}"))))];

    /// <summary>
    /// Calls <paramref name="call"/> on the contributor: a built-in one directly, an addon's in a new scope of its provider,
    /// inside <see cref="AddonFailureGuard"/> and within <see cref="Timeout"/> (also when it ignores the token).
    /// </summary>
    public async Task<ContributionResult<T>> InvokeAsync<T>(ViewContribution contribution, Func<IViewContributor, CancellationToken, Task<T>> call,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        ArgumentNullException.ThrowIfNull(call);
        if (contribution.AddonId is null)
            return new(await call((IViewContributor)services.GetRequiredService(contribution.ContributorType), cancellationToken).ConfigureAwait(false), false);
        if (registry.Find(contribution.AddonId) is not { } addon)
            return new(default, true);
        T? value = default;
        var ok = await guard.RunAsync(addon.Id, contribution.What, async () =>
        {
            using var limit = new CancellationTokenSource(Timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            await using var scope = addon.Services.CreateAsyncScope();
            var contributor = (IViewContributor)scope.ServiceProvider.GetRequiredService(contribution.ContributorType);
            // WaitAsync also ends a contribution that ignores its token.
            value = await call(contributor, linked.Token).WaitAsync(Timeout, time, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return ok ? new(value, false) : new(default, true);
    }

    private IEnumerable<LoadedAddon> Available(AddonAvailabilitySnapshot addons, string key)
    {
        ArgumentNullException.ThrowIfNull(addons);
        return registry.Addons.Where(a => addons.Has(a.Id, key));
    }

    private LoadedAddon? Owner(ILibraryTypeHandler type, AddonAvailabilitySnapshot addons) =>
        type.AddonId is { } id && addons.Has(id, AddonContributes.LibraryTypes) ? registry.Find(id) : null;
}
