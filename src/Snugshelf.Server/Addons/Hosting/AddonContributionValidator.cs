using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing.Patterns;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.ViewContributions;
using Snugshelf.Server.Addons.Legacy;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Registries;
using Snugshelf.Server.Views.Engine;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>
/// Step and export part names, read from instances because the contract declares them as properties, and the library
/// types with the kinds they returned at load, the metadata and catalogue providers, request backends and media managers
/// with their static members, the import sources with their capabilities and the feed source with its library types
/// (fixed for the start).
/// </summary>
public sealed record AddonNamedTypes(
    IReadOnlyList<(string Name, Type Type)> HousekeepingSteps,
    IReadOnlyList<(string Name, Type Type)> RestoreFollowUpSteps,
    IReadOnlyList<(string Name, Type Type)> StartupSteps,
    IReadOnlyList<(string Name, Type Type)> ExportParts,
    IReadOnlyList<AddonLibraryType> LibraryTypes,
    IReadOnlyList<AddonMetadataProvider> MetadataProviders,
    IReadOnlyList<AddonCatalogueProvider> CatalogueProviders,
    IReadOnlyList<AddonRequestBackend> RequestBackends,
    IReadOnlyList<AddonMediaManager> MediaManagers,
    IReadOnlyList<AddonImportSource> ImportSources,
    AddonFeedSource? FeedSource);

/// <summary>A library type of an addon as read at load: the singleton instance and its kinds.</summary>
public sealed record AddonLibraryType(string Name, ILibraryType Type, IReadOnlyList<KindDescriptor> Kinds);

/// <summary>
/// What an addon's contributions may not take: the built-in names and the addons committed before it (<see cref="AddonLoadOrder"/>);
/// with the operations the host declares per addon, the only ones it may answer.
/// </summary>
public sealed record AddonTakenNames(BuiltInContributionNames BuiltIns, IReadOnlyList<LoadedAddon> Earlier, ILegacyOperations LegacyOperations)
{
    public static AddonTakenNames None { get; } = new(new BuiltInContributionNames([], [], [], []), [], new NoLegacyOperations());
}

/// <summary>
/// The check "contributions valid" of work package scope item 3: local names, no duplicate inside a registry (names are
/// prefixed with the addon id, so nothing collides with core or another addon), rank and order bands, timer interval
/// 1 min..24 h, setting types and values, CSP directive and host syntax, a rule for every client event type and the
/// visibility self-check, reserved endpoint segments, and every contribution listed in <c>contributes</c>. Contract
/// 1.3.0 adds (plan m8-ext-library-types scope 2): library type and kind names against the built-in types and earlier
/// addons, valid role chains, engines, the English label, views only for own kinds and types, slots, route shapes,
/// navigation and settings tab keys, notification kinds and endpoint names. Contract 1.4.0 adds the metadata and
/// catalogue providers (D169, partial <c>AddonContributionValidator.Providers.cs</c>), contract 1.5.0 the request backends
/// and media managers (partial <c>AddonContributionValidator.Services.cs</c>), contract 1.6.0 the import sources and the feed
/// source (partials <c>AddonContributionValidator.Imports.cs</c> and <c>.Feeds.cs</c>), contract 1.8.0 the first-party
/// registrations (partial <c>AddonContributionValidator.FirstParty.cs</c>) and the delay of a timer's first run.
/// </summary>
public static partial class AddonContributionValidator
{
    public static readonly TimeSpan MinTimerInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxTimerInterval = TimeSpan.FromHours(24);
    public const int MinHubOrder = 100;
    public const int MaxHubOrder = 199;

    /// <summary>First segments of <c>/api/v1/addons/&lt;id&gt;/</c> the host serves itself.</summary>
    public static IReadOnlySet<string> ReservedSegments { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "openapi.json", "enabled", "update", "confirm", "removal", "delete-data" };

    public static IReadOnlySet<Type> SettingTypes { get; } = new HashSet<Type>
    {
        typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(TimeSpan),
    };

    [GeneratedRegex("^(\\*\\.)?[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*(:[0-9]{1,5})?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CspHostPattern();

    /// <summary>Host syntax of a CSP source: a host name, optionally <c>*.</c> in front and a port, no scheme or path.</summary>
    public static bool IsCspHost(string? host) => host is { Length: > 0 and <= 253 } && CspHostPattern().IsMatch(host);

    /// <summary>The translation key of a library type's label.</summary>
    public static string LibraryTypeLabelKey(string name) => "libraryTypes." + name;

    /// <summary>The view route of a settings tab, relative to <c>addon/&lt;addonId&gt;/</c>.</summary>
    public static string SettingsTabRoute(string key) => "settings/" + key;

    /// <summary>The key of an addon's navigation entry or settings tab: <c>addon:&lt;addonId&gt;:&lt;key&gt;</c>.</summary>
    public static string ViewKey(string addonId, string key) => "addon:" + addonId + ":" + key;

    /// <summary>The full view route pattern of an addon route: <c>addon/&lt;addonId&gt;/&lt;pattern&gt;</c>.</summary>
    public static string RoutePattern(string addonId, string pattern) => "addon/" + addonId + "/" + pattern;

    /// <summary>Throws <see cref="AddonContributionException"/> with the first problem; returns the names read from instances.</summary>
    public static AddonNamedTypes Validate(AddonManifest manifest, AddonContributions contributions, IServiceProvider services,
        AddonTexts texts, AddonTakenNames taken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(contributions);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(taken);

        CheckFirstPartyOnly(manifest, contributions);
        Names("job", contributions.Jobs.Select(j => j.Name));
        Names("timer", contributions.Timers.Select(t => t.Name));
        Names("lock", contributions.Locks.Select(l => l.Name));
        Names("client event", contributions.ClientEvents.Select(e => e.Name));
        Names("audit kind", contributions.AuditKinds);
        Names("setting", contributions.Settings.Select(s => s.Name));
        Names("home hub", contributions.Hubs.Select(h => h.Name));
        Names("health check", contributions.HealthChecks.Select(h => h.Name));
        Names("meter", contributions.Meters);
        Names("theme source", contributions.ThemeSources.Select(t => t.Name));
        Names("notification kind", contributions.NotificationKinds.Select(k => k.Name));
        Names("navigation entry", contributions.NavigationEntries.Select(n => n.Key));
        Names("settings tab", contributions.SettingsTabs.Select(t => t.Key));
        Names("slot section", contributions.SlotSections.Select(t => t.Name));
        Names("endpoint name", contributions.Endpoints.Select(e => e.Name).OfType<string>());

        foreach (var timer in contributions.Timers)
        {
            if (timer.Interval < MinTimerInterval || timer.Interval > MaxTimerInterval)
                Fail($"timer '{timer.Name}': interval {timer.Interval} is outside {MinTimerInterval}..{MaxTimerInterval}.");
            if (timer.FirstRunAfter < TimeSpan.Zero || timer.FirstRunAfter > timer.Interval)
                Fail($"timer '{timer.Name}': the first run after {timer.FirstRunAfter} is outside {TimeSpan.Zero}..{timer.Interval}.");
        }
        foreach (var clientEvent in contributions.ClientEvents)
            CheckRule(clientEvent);
        foreach (var source in contributions.CspSources)
            CheckCspSource("CSP source", source);
        Unique("CSP source", contributions.CspSources.Select(c => c.ToString()));
        foreach (var setting in contributions.Settings)
        {
            if (!SettingTypes.Contains(setting.ValueType))
                Fail($"setting '{setting.Name}': type {setting.ValueType.Name} is not supported (string, bool, int, long, double, TimeSpan).");
            if (setting.DefaultValue is null && setting.ValueType != typeof(string))
                Fail($"setting '{setting.Name}' has no default value.");
            if (setting.Validate?.Invoke(setting.DefaultValue) is { } error)
                Fail($"setting '{setting.Name}': the default value is invalid: {error}");
        }
        foreach (var hub in contributions.Hubs)
        {
            if (hub.Order is < MinHubOrder or > MaxHubOrder)
                Fail($"home hub '{hub.Name}': order {hub.Order} is outside the addon band {MinHubOrder}..{MaxHubOrder}.");
            if (!hub.Titles.TryGetValue("en", out var english) || string.IsNullOrWhiteSpace(english))
                Fail($"home hub '{hub.Name}' has no English title.");
        }
        CheckMergePolicies(contributions.MergePolicies);
        if (contributions.StoreUpgrades.Count > 1)
            Fail("more than one store upgrade is registered.");
        CheckEndpoints(contributions.Endpoints);
        CheckLegacyOperations(manifest.Id, contributions.LegacyOperations, taken.LegacyOperations);
        var libraryTypes = CheckLibraryTypes(contributions.LibraryTypes, services, texts, taken);
        CheckLibraryCspSources(contributions.LibraryCspSources, libraryTypes);
        CheckViews(manifest.Id, contributions, libraryTypes, taken.BuiltIns);
        var (metadataProviders, catalogueProviders) = CheckProviders(manifest.Id, contributions, services, texts, taken);
        var (requestBackends, mediaManagers) = CheckServices(contributions, services, texts);
        var importSources = CheckImports(contributions, texts);
        var feedSource = CheckFeeds(contributions, services, texts, taken, libraryTypes);

        var named = new AddonNamedTypes(
            Instances<IAddonHousekeepingStep>(services, contributions.HousekeepingSteps, s => s.Name),
            Instances<IAddonRestoreFollowUpStep>(services, contributions.RestoreFollowUpSteps, s => s.Name),
            Instances<IAddonStartupStep>(services, contributions.StartupSteps, s => s.Name),
            Instances<IAddonExportPart>(services, contributions.ExportParts, p => p.Name),
            libraryTypes,
            metadataProviders,
            catalogueProviders,
            requestBackends,
            mediaManagers,
            importSources,
            feedSource);
        Names("step", [.. named.HousekeepingSteps.Select(s => s.Name), .. named.RestoreFollowUpSteps.Select(s => s.Name), .. named.StartupSteps.Select(s => s.Name)]);
        Names("export part", named.ExportParts.Select(p => p.Name));
        if (named.ExportParts.FirstOrDefault(p => p.Name is "user" or "userItem") is { Name: { } reserved })
            Fail($"export part '{reserved}': the name is taken by the exported store rows.");

        Listed(manifest, AddonContributes.Jobs, contributions.Jobs.Select(j => j.Name));
        Listed(manifest, AddonContributes.Timers, contributions.Timers.Select(t => t.Name));
        Listed(manifest, AddonContributes.Locks, contributions.Locks.Select(l => l.Name));
        Listed(manifest, AddonContributes.ClientEvents, contributions.ClientEvents.Select(e => e.Name));
        Listed(manifest, AddonContributes.AuditKinds, contributions.AuditKinds);
        Listed(manifest, AddonContributes.Settings, contributions.Settings.Select(s => s.Name));
        Listed(manifest, AddonContributes.Csp, contributions.CspSources.Concat(contributions.LibraryCspSources.Select(s => s.Source)).Select(c => c.ToString()));
        Listed(manifest, AddonContributes.LegacyOperations, contributions.LegacyOperations.Select(o => o.OperationId));
        Listed(manifest, AddonContributes.Hubs, contributions.Hubs.Select(h => h.Name));
        Listed(manifest, AddonContributes.Endpoints, contributions.Endpoints.Select(e => e.ToString()));
        Listed(manifest, AddonContributes.Steps,
            [.. named.HousekeepingSteps.Select(s => s.Name), .. named.RestoreFollowUpSteps.Select(s => s.Name), .. named.StartupSteps.Select(s => s.Name)]);
        Listed(manifest, AddonContributes.HealthChecks, contributions.HealthChecks.Select(h => h.Name));
        Listed(manifest, AddonContributes.ThemeSources, contributions.ThemeSources.Select(t => t.Name));
        Listed(manifest, AddonContributes.LibraryTypes, libraryTypes.Select(t => t.Name));
        Listed(manifest, AddonContributes.Engines, libraryTypes.SelectMany(t => t.Kinds).Select(k => k.Engine).OfType<string>().Distinct(StringComparer.Ordinal));
        Listed(manifest, AddonContributes.Routes, contributions.ViewRoutes.Select(r => r.Pattern));
        Listed(manifest, AddonContributes.Slots, contributions.SlotSections.Select(s => s.ToString()));
        Listed(manifest, AddonContributes.Navigation, contributions.NavigationEntries.Select(n => n.Key));
        Listed(manifest, AddonContributes.SettingsTabs, contributions.SettingsTabs.Select(t => t.Key));
        Listed(manifest, AddonContributes.NotificationKinds, contributions.NotificationKinds.Select(k => k.Name));
        Listed(manifest, AddonContributes.MetadataProviders, metadataProviders.Select(p => p.Id));
        Listed(manifest, AddonContributes.CatalogueProviders, catalogueProviders.Select(p => p.Id));
        Listed(manifest, AddonContributes.RequestBackends, requestBackends.Select(b => b.Kind));
        Listed(manifest, AddonContributes.MediaManagers, mediaManagers.Select(m => m.Kind));
        Listed(manifest, AddonContributes.ImportSources, importSources.Select(s => s.Name));
        Listed(manifest, AddonContributes.FeedSources, feedSource is null ? [] : [feedSource.Name]);
        return named;
    }

    private static List<AddonLibraryType> CheckLibraryTypes(IReadOnlyList<AddonLibraryTypeRegistration> registrations, IServiceProvider services,
        AddonTexts texts, AddonTakenNames taken)
    {
        if (registrations.FirstOrDefault(r => !LibraryTypeRules.IsValidName(r.Name)) is { } invalid)
            Fail($"library type '{invalid.Name}': the name does not match {LibraryTypeRules.NamePattern}.");
        Unique("library type", registrations.Select(r => r.Name));

        var builtInTypes = taken.BuiltIns.LibraryTypes;
        var earlier = taken.Earlier.SelectMany(a => a.Named.LibraryTypes.Select(t => (Owner: "addon " + a.Id, t.Name, t.Kinds))).ToList();
        var known = new Dictionary<string, (KindDescriptor Descriptor, string Owner)>(StringComparer.Ordinal);
        foreach (var (name, kinds) in builtInTypes)
            Remember(known, kinds, $"built-in library type '{name}'");
        foreach (var (owner, name, kinds) in earlier)
            Remember(known, kinds, $"library type '{name}' of {owner}");

        var result = new List<AddonLibraryType>();
        foreach (var registration in registrations)
        {
            var name = registration.Name;
            if (builtInTypes.Any(t => t.Name == name))
                Fail($"library type '{name}' is already registered by the built-in library types.");
            if (earlier.FirstOrDefault(t => t.Name == name) is { Owner: { } owner })
                Fail($"library type '{name}' is already registered by {owner}.");

            var (type, kinds, hasItems) = Read(registration, services);
            if (kinds.Any(k => k is null))
                Fail($"library type '{name}' lists a null kind.");
            Unique($"kind of library type '{name}'", kinds.Select(k => k.Name));
            if (!hasItems && kinds.Count > 0)
                Fail($"library type '{name}' holds no items but registers kinds.");
            if (hasItems && !KindRoles.FormChain(kinds.Select(k => k.Role)))
                Fail($"the kinds of library type '{name}' form no valid chain (a standalone kind, or a series, a series-group and a series-entry kind).");
            foreach (var kind in kinds)
            {
                if (known.TryGetValue(kind.Name, out var existing) && existing.Descriptor != kind)
                    Fail($"kind '{kind.Name}' of library type '{name}' differs from the kind of the same name of {existing.Owner}.");
            }
            Remember(known, kinds, $"library type '{name}'");
            if (!texts.Contains(AddonTexts.Fallback, LibraryTypeLabelKey(name)))
                Fail($"library type '{name}' has no English label ('{LibraryTypeLabelKey(name)}' in {AddonTexts.FolderName}/{AddonTexts.Fallback}.json).");
            result.Add(new AddonLibraryType(name, type, kinds));
        }
        return result;
    }

    private static (ILibraryType Type, List<KindDescriptor> Kinds, bool HasItems) Read(AddonLibraryTypeRegistration registration, IServiceProvider services)
    {
        var name = registration.Name;
        try
        {
            var type = (ILibraryType)services.GetRequiredService(registration.TypeType);
            List<KindDescriptor> kinds = [.. type.Kinds ?? throw new InvalidOperationException("its kinds are null.")];
            if (type.Name != name)
                Fail($"library type '{name}': the type calls itself '{type.Name}'.");
            return (type, kinds, type.HasItems);
        }
        catch (AddonContributionException)
        {
            throw;
        }
#pragma warning disable CA1031 // A library type that throws while it is read (an invalid kind descriptor) refuses the addon with the reason.
        catch (Exception e)
#pragma warning restore CA1031
        {
            throw new AddonContributionException($"library type '{name}': {e.Message}");
        }
    }

    private static void Remember(Dictionary<string, (KindDescriptor, string)> known, IEnumerable<KindDescriptor> kinds, string owner)
    {
        foreach (var kind in kinds)
            known.TryAdd(kind.Name, (kind, owner));
    }

    private static void CheckViews(string addonId, AddonContributions contributions, IReadOnlyList<AddonLibraryType> libraryTypes, BuiltInContributionNames builtIns)
    {
        var ownTypes = libraryTypes.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var ownKinds = libraryTypes.SelectMany(t => t.Kinds).Select(k => k.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var view in contributions.ItemViews)
        {
            if (view.Kinds.Count == 0)
                Fail($"item view {view.ContributorType.Name} names no kind.");
            if (view.Kinds.FirstOrDefault(k => !ownKinds.Contains(k)) is { } foreign)
                Fail($"item view for kind '{foreign}': the kind is not a kind of this addon's library types.");
        }
        Unique("item view for kind", contributions.ItemViews.SelectMany(v => v.Kinds));
        if (contributions.LibraryViews.FirstOrDefault(v => !ownTypes.Contains(v.LibraryType)) is { } library)
            Fail($"library view for '{library.LibraryType}': the library type is not one of this addon's.");
        Unique("library view for", contributions.LibraryViews.Select(v => v.LibraryType));
        foreach (var tab in contributions.LibraryTabs)
        {
            if (!ownTypes.Contains(tab.LibraryType))
                Fail($"library tab '{tab.Key}' for '{tab.LibraryType}': the library type is not one of this addon's.");
            if (!AddonNames.IsValidLocalName(tab.Key))
                Fail($"library tab '{tab.Key}': the key does not match {AddonNames.LocalNamePattern}.");
        }
        Unique("library tab", contributions.LibraryTabs.Select(t => t.LibraryType + "/" + t.Key));
        if (contributions.SlotSections.FirstOrDefault(s => !ViewSlots.IsKnown(s.Slot)) is { } section)
            Fail($"slot section '{section}': the slot is not one of {string.Join(", ", ViewSlots.All)}.");
        if (contributions.NavigationEntries.FirstOrDefault(n => builtIns.NavigationKeys.Contains(ViewKey(addonId, n.Key))) is { } entry)
            Fail($"navigation entry '{entry.Key}': the key {ViewKey(addonId, entry.Key)} is taken by a built-in entry.");
        if (contributions.SettingsTabs.FirstOrDefault(t => builtIns.SettingsTabKeys.Contains(ViewKey(addonId, t.Key))) is { } settings)
            Fail($"settings tab '{settings.Key}': the key {ViewKey(addonId, settings.Key)} is taken by a built-in tab.");
        CheckRoutes(addonId, contributions, builtIns);
    }

    private static void CheckRoutes(string addonId, AddonContributions contributions, BuiltInContributionNames builtIns)
    {
        var shapes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pattern in builtIns.RoutePatterns)
            shapes.TryAdd(new ViewRoutePattern(pattern).Shape, $"the built-in route '{pattern}'");
        var routes = contributions.ViewRoutes.Select(r => (Pattern: r.Pattern, What: $"route '{r.Pattern}'"))
            .Concat(contributions.SettingsTabs.Select(t => (Pattern: SettingsTabRoute(t.Key), What: $"settings tab '{t.Key}'")));
        foreach (var (pattern, what) in routes)
        {
            if (string.IsNullOrWhiteSpace(pattern) || pattern.StartsWith('/') || pattern.EndsWith('/'))
                Fail($"{what}: the pattern is relative, not empty and has no leading or trailing '/'.");
            ViewRoutePattern parsed;
            try
            {
                parsed = new ViewRoutePattern(RoutePattern(addonId, pattern));
            }
            catch (ArgumentException e)
            {
                throw new AddonContributionException($"{what}: the pattern is invalid ({e.Message})");
            }
            if (!shapes.TryAdd(parsed.Shape, what))
                Fail($"{what} has the shape of {shapes[parsed.Shape]}.");
        }
    }

    /// <summary>
    /// Reads every setting from <paramref name="section"/> (<c>Addons:&lt;addonId&gt;</c>), converts and validates it;
    /// throws <see cref="AddonContributionException"/> for an invalid value.
    /// </summary>
    public static IReadOnlyDictionary<string, object?> ReadSettings(IEnumerable<AddonSettingRegistration> settings, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(section);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var setting in settings)
        {
            var text = section[setting.Name];
            object? value = setting.DefaultValue;
            if (text is not null)
            {
                if (!TryConvert(text, setting.ValueType, out value))
                    Fail($"setting '{setting.Name}': '{text}' is not a {setting.ValueType.Name}.");
                if (setting.Validate?.Invoke(value) is { } error)
                {
                    // A text may be a secret, and the reason is stored, logged and shown.
                    var shown = setting.ValueType == typeof(string) ? "the value" : $"'{text}'";
                    Fail($"setting '{setting.Name}': {shown} is invalid: {error}");
                }
            }
            values[setting.Name] = value;
        }
        return values;
    }

    public static bool TryConvert(string text, Type type, out object? value)
    {
        ArgumentNullException.ThrowIfNull(text);
        value = null;
        if (type == typeof(string))
            value = text;
        else if (type == typeof(bool) && bool.TryParse(text, out var flag))
            value = flag;
        else if (type == typeof(int) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            value = number;
        else if (type == typeof(long) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var big))
            value = big;
        else if (type == typeof(double) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && double.IsFinite(real))
            value = real;
        else if (type == typeof(TimeSpan) && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span))
            value = span;
        return value is not null;
    }

    private static void CheckRule(AddonClientEventRegistration clientEvent)
    {
        if (clientEvent.Rule is null)
            Fail($"client event '{clientEvent.Name}' has no visibility rule.");
        using var empty = JsonDocument.Parse("{}");
        try
        {
            clientEvent.Rule(new AddonSubscriber(Guid.Empty, false), empty.RootElement);
        }
#pragma warning disable CA1031 // The self-check reports any exception of the addon's rule as the reason.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Fail($"client event '{clientEvent.Name}': the visibility rule threw in the self-check ({e.GetType().Name}: {e.Message}).");
        }
    }

    private static void CheckMergePolicies(IReadOnlyList<AddonMergePolicyRegistration> policies)
    {
        foreach (var policy in policies)
        {
            if (string.IsNullOrEmpty(policy.KeyPrefix) || policy.KeyPrefix.StartsWith('$') || policy.KeyPrefix.Length > IAddonStore.MaxKeyLength)
                Fail($"merge policy '{policy.KeyPrefix}': a key prefix is 1 to {IAddonStore.MaxKeyLength} characters and does not start with '$'.");
            if (!Enum.IsDefined(policy.Policy))
                Fail($"merge policy '{policy.KeyPrefix}': policy {policy.Policy} is unknown.");
            if ((policy.Policy == AddonMergePolicy.Custom) != (policy.Custom is not null))
                Fail($"merge policy '{policy.KeyPrefix}': a callback belongs to the custom policy and only to it.");
        }
        Unique("merge policy prefix", policies.Select(p => p.KeyPrefix));
    }

    private static void CheckEndpoints(IReadOnlyList<AddonEndpointDescriptor> endpoints)
    {
        var routes = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var pattern = endpoint.Pattern;
            if (pattern.Length == 0 || pattern.StartsWith('/') || pattern.StartsWith('~') || pattern.EndsWith('/'))
                Fail($"endpoint '{endpoint}': the pattern is relative, not empty and has no leading or trailing '/'.");
            if (!Enum.IsDefined(endpoint.Policy) || !Enum.IsDefined(endpoint.RateLimit))
                Fail($"endpoint '{endpoint}': unknown policy or rate limit.");
            RoutePattern parsed;
            try
            {
                parsed = RoutePatternFactory.Parse(pattern);
            }
            catch (RoutePatternException e)
            {
                throw new AddonContributionException($"endpoint '{endpoint}': the pattern is invalid ({e.Message}).");
            }
            var first = parsed.PathSegments[0];
            if (first.IsSimple && first.Parts[0] is RoutePatternLiteralPart literal && ReservedSegments.Contains(literal.Content))
                Fail($"endpoint '{endpoint}': the first segment '{literal.Content}' is reserved for the host.");
            // Parameter names do not distinguish routes: "a/{x}" and "a/{y}" match the same requests.
            routes.Add(endpoint.Method + " " + string.Join('/', parsed.PathSegments.Select(s => s.IsSimple && s.Parts[0] is RoutePatternLiteralPart l
                ? l.Content.ToLowerInvariant()
                : "{}")));
        }
        var duplicate = routes.Select((route, index) => (route, index)).GroupBy(r => r.route, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            Fail($"endpoint '{endpoints[duplicate.First().index]}' collides with '{endpoints[duplicate.Skip(1).First().index]}'.");
    }

    private static List<(string Name, Type Type)> Instances<T>(IServiceProvider services, IEnumerable<Type> types, Func<T, string> name)
        where T : class
    {
        var result = new List<(string, Type)>();
        foreach (var type in types)
        {
            using var scope = services.CreateScope();
            var instance = (T)scope.ServiceProvider.GetRequiredService(type);
            result.Add((name(instance), type));
        }
        return result;
    }

    private static void Names(string what, IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.FirstOrDefault(n => !AddonNames.IsValidLocalName(n)) is { } bad)
            Fail($"{what} '{bad}': the name does not match {AddonNames.LocalNamePattern}.");
        Unique(what, list);
    }

    private static void Unique(string what, IEnumerable<string> names)
    {
        var duplicate = names.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            Fail($"{what} '{duplicate.Key}' is registered twice.");
    }

    private static void Listed(AddonManifest manifest, string key, IEnumerable<string> registered)
    {
        var listed = manifest.Contributed(key).ToHashSet(StringComparer.Ordinal);
        if (registered.FirstOrDefault(r => !listed.Contains(r)) is { } hidden)
            Fail($"'{hidden}' is registered but not listed in contributes.{key}.");
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string reason) => throw new AddonContributionException(reason);
}
