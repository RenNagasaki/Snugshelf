using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing.Patterns;
using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Lifecycle;
using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Hosting;

/// <summary>Step and export part names, read from instances because the contract declares them as properties.</summary>
public sealed record AddonNamedTypes(
    IReadOnlyList<(string Name, Type Type)> HousekeepingSteps,
    IReadOnlyList<(string Name, Type Type)> RestoreFollowUpSteps,
    IReadOnlyList<(string Name, Type Type)> StartupSteps,
    IReadOnlyList<(string Name, Type Type)> ExportParts);

/// <summary>
/// The check "contributions valid" of work package scope item 3: local names, no duplicate inside a registry (names are
/// prefixed with the addon id, so nothing collides with core or another addon), rank and order bands, timer interval
/// 1 min..24 h, setting types and values, CSP directive and host syntax, a rule for every client event type and the
/// visibility self-check, reserved endpoint segments, and every contribution listed in <c>contributes</c>.
/// </summary>
public static partial class AddonContributionValidator
{
    public static readonly TimeSpan MinTimerInterval = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaxTimerInterval = TimeSpan.FromHours(24);
    public const int MinHubOrder = 100;
    public const int MaxHubOrder = 199;

    /// <summary>First segments of <c>/api/v1/addons/&lt;id&gt;/</c> the host serves itself.</summary>
    public static IReadOnlySet<string> ReservedSegments { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "openapi.json", "enabled" };

    public static IReadOnlySet<Type> SettingTypes { get; } = new HashSet<Type>
    {
        typeof(string), typeof(bool), typeof(int), typeof(long), typeof(double), typeof(TimeSpan),
    };

    [GeneratedRegex("^(\\*\\.)?[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*(:[0-9]{1,5})?$", RegexOptions.CultureInvariant)]
    private static partial Regex CspHostPattern();

    /// <summary>Host syntax of a CSP source: a host name, optionally <c>*.</c> in front and a port, no scheme or path.</summary>
    public static bool IsCspHost(string? host) => host is { Length: > 0 and <= 253 } && CspHostPattern().IsMatch(host);

    /// <summary>Throws <see cref="AddonContributionException"/> with the first problem; returns the names read from instances.</summary>
    public static AddonNamedTypes Validate(AddonManifest manifest, AddonContributions contributions, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(contributions);
        ArgumentNullException.ThrowIfNull(services);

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

        foreach (var timer in contributions.Timers)
        {
            if (timer.Interval < MinTimerInterval || timer.Interval > MaxTimerInterval)
                Fail($"timer '{timer.Name}': interval {timer.Interval} is outside {MinTimerInterval}..{MaxTimerInterval}.");
        }
        foreach (var clientEvent in contributions.ClientEvents)
            CheckRule(clientEvent);
        foreach (var source in contributions.CspSources)
        {
            if (!Enum.IsDefined(source.Directive))
                Fail($"CSP source '{source.Host}': directive {source.Directive} is unknown.");
            if (!IsCspHost(source.Host))
                Fail($"CSP source '{source.Host}' is not a host (lowercase host name, optional '*.' and port, no scheme or path).");
        }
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

        var named = new AddonNamedTypes(
            Instances<IAddonHousekeepingStep>(services, contributions.HousekeepingSteps, s => s.Name),
            Instances<IAddonRestoreFollowUpStep>(services, contributions.RestoreFollowUpSteps, s => s.Name),
            Instances<IAddonStartupStep>(services, contributions.StartupSteps, s => s.Name),
            Instances<IAddonExportPart>(services, contributions.ExportParts, p => p.Name));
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
        Listed(manifest, AddonContributes.Csp, contributions.CspSources.Select(c => c.ToString()));
        Listed(manifest, AddonContributes.Hubs, contributions.Hubs.Select(h => h.Name));
        Listed(manifest, AddonContributes.Endpoints, contributions.Endpoints.Select(e => e.ToString()));
        Listed(manifest, AddonContributes.Steps,
            [.. named.HousekeepingSteps.Select(s => s.Name), .. named.RestoreFollowUpSteps.Select(s => s.Name), .. named.StartupSteps.Select(s => s.Name)]);
        Listed(manifest, AddonContributes.HealthChecks, contributions.HealthChecks.Select(h => h.Name));
        Listed(manifest, AddonContributes.ThemeSources, contributions.ThemeSources.Select(t => t.Name));
        return named;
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
                    Fail($"setting '{setting.Name}': '{text}' is invalid: {error}");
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
