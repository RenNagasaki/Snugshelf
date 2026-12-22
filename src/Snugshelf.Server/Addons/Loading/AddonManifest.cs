using System.Text.Json;
using System.Text.RegularExpressions;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>The <c>addon.json</c> of an installed addon (ADDONS.md 4.1), after <see cref="AddonManifestParser"/> checked it.</summary>
public sealed record AddonManifest(
    string Id,
    string Version,
    string Contract,
    string? MinServerVersion,
    string EntryAssembly,
    string EntryType,
    string? Publisher,
    string? License,
    string? Source,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> Descriptions,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Contributes,
    int StoreSchemaVersion)
{
    public const string FileName = "addon.json";

    /// <summary>The entries of <paramref name="key"/> in <c>contributes</c>, empty when absent.</summary>
    public IReadOnlyList<string> Contributed(string key) => Contributes.TryGetValue(key, out var values) ? values : [];
}

/// <summary>The keys of <c>contributes</c> (work package scope item 3).</summary>
public static class AddonContributes
{
    public const string Jobs = "jobs";
    public const string Timers = "timers";
    public const string Locks = "locks";
    public const string ClientEvents = "clientEvents";
    public const string AuditKinds = "auditKinds";
    public const string Settings = "settings";
    public const string Csp = "csp";
    public const string Hubs = "hubs";
    public const string Endpoints = "endpoints";
    public const string Steps = "steps";
    public const string HealthChecks = "healthChecks";
    public const string ThemeSources = "themeSources";
    public const string LibraryTypes = "libraryTypes";
    public const string Engines = "engines";
    public const string Routes = "routes";
    public const string Slots = "slots";
    public const string Navigation = "navigation";
    public const string SettingsTabs = "settingsTabs";
    public const string NotificationKinds = "notificationKinds";
    public const string MetadataProviders = "metadataProviders";
    public const string CatalogueProviders = "catalogueProviders";
    public const string RequestBackends = "requestBackends";
    public const string MediaManagers = "mediaManagers";
    public const string ImportSources = "importSources";
    public const string FeedSources = "feedSources";

    /// <summary>
    /// Keys whose registrations the loader checks against the manifest; <see cref="Engines"/> lists the engines of the
    /// addon's kinds, <see cref="Slots"/> its slot sections as <c>"&lt;slot&gt;:&lt;name&gt;"</c>.
    /// </summary>
    public static IReadOnlyList<string> Checked { get; } =
    [
        Jobs, Timers, Locks, ClientEvents, AuditKinds, Settings, Csp, Hubs, Endpoints, Steps, HealthChecks, ThemeSources,
        LibraryTypes, Engines, Routes, Slots, Navigation, SettingsTabs, NotificationKinds, MetadataProviders, CatalogueProviders,
        RequestBackends, MediaManagers, ImportSources, FeedSources,
    ];

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(Checked, StringComparer.Ordinal);
}

/// <summary>A manifest that failed a rule; <see cref="Reason"/> is the text for <c>AddonState.Reason</c>.</summary>
public sealed class AddonManifestException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}

/// <summary>
/// The rule "manifest valid" of ADDONS.md 4.2 and the work package scope item 3: a JSON object; <c>id</c> reverse-DNS,
/// lowercase, at most 100 characters, equal to the state row and the folder name, not <c>snugshelf.*</c> for an addon
/// from the config folder; <c>version</c> equal to the installed version; <c>entry.assembly</c> a plain file name in the
/// folder; <c>names.en</c>; <c>storeSchemaVersion</c> an integer of at least 0; <c>contributes</c> with known keys only.
/// </summary>
public static partial class AddonManifestParser
{
    public const int MaxIdLength = 100;

    /// <summary>First-party ids (ADDONS.md 4.1); an addon installed into the config folder may not use them.</summary>
    public const string ReservedIdPrefix = "snugshelf.";

    [GeneratedRegex("^[a-z0-9]+(\\.[a-z0-9-]+)+$", RegexOptions.CultureInvariant)]
    public static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is { Length: > 0 and <= MaxIdLength } && IdPattern().IsMatch(id);

    /// <summary>Reads and checks <c>addon.json</c> in <paramref name="folder"/>; throws <see cref="AddonManifestException"/>.</summary>
    public static AddonManifest Read(string folder, string expectedId, string expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var path = Path.Combine(folder, AddonManifest.FileName);
        if (!File.Exists(path))
            throw new AddonManifestException($"{AddonManifest.FileName} is missing in the addon folder.");
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (IOException e)
        {
            throw new AddonManifestException($"{AddonManifest.FileName} cannot be read: {e.Message}");
        }
        return Parse(json, expectedId, expectedVersion, folder);
    }

    public static AddonManifest Parse(string json, string expectedId, string expectedVersion, string folder)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new AddonManifestException($"{AddonManifest.FileName} is not valid JSON: {e.Message}");
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new AddonManifestException($"{AddonManifest.FileName} is not a JSON object.");

            var id = RequiredString(root, "id");
            if (!IsValidId(id))
                throw new AddonManifestException($"id '{id}' is not a lowercase reverse-DNS id ({IdPattern()}) of at most {MaxIdLength} characters.");
            if (!string.Equals(id, expectedId, StringComparison.Ordinal))
                throw new AddonManifestException($"id '{id}' differs from the installed addon '{expectedId}'.");
            var folderName = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)));
            if (!string.Equals(id, folderName, StringComparison.Ordinal))
                throw new AddonManifestException($"id '{id}' differs from its folder name '{folderName}'.");
            if (id.StartsWith(ReservedIdPrefix, StringComparison.Ordinal))
                throw new AddonManifestException($"id '{id}' uses the prefix '{ReservedIdPrefix}', which is reserved for first-party addons.");

            var version = RequiredString(root, "version");
            if (!string.Equals(version, expectedVersion, StringComparison.Ordinal))
                throw new AddonManifestException($"version '{version}' differs from the installed version '{expectedVersion}'.");

            var contract = RequiredString(root, "contract");
            var minServerVersion = OptionalString(root, "minServerVersion");
            if (minServerVersion is not null && !SemanticVersion.TryParse(minServerVersion, out _))
                throw new AddonManifestException($"minServerVersion '{minServerVersion}' is not a version.");

            if (!root.TryGetProperty("entry", out var entry) || entry.ValueKind != JsonValueKind.Object)
                throw new AddonManifestException("entry is missing or not an object.");
            var assembly = RequiredString(entry, "assembly", "entry.assembly");
            if (assembly != Path.GetFileName(assembly) || assembly is "." or ".." || assembly.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || assembly.Contains('/', StringComparison.Ordinal) || assembly.Contains('\\', StringComparison.Ordinal))
                throw new AddonManifestException($"entry.assembly '{assembly}' is not a plain file name.");
            if (!File.Exists(Path.Combine(folder, assembly)))
                throw new AddonManifestException($"entry.assembly '{assembly}' is not in the addon folder.");
            var type = RequiredString(entry, "type", "entry.type");

            var names = StringMap(root, "names");
            if (!names.TryGetValue("en", out var english) || string.IsNullOrWhiteSpace(english))
                throw new AddonManifestException("names.en is missing.");

            var storeSchemaVersion = 0;
            if (root.TryGetProperty("storeSchemaVersion", out var schema))
            {
                if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out storeSchemaVersion) || storeSchemaVersion < 0)
                    throw new AddonManifestException($"storeSchemaVersion '{schema.GetRawText()}' is not an integer of at least 0.");
            }

            return new AddonManifest(id, version, contract, minServerVersion, assembly, type,
                OptionalString(root, "publisher"), OptionalString(root, "license"), OptionalString(root, "source"),
                names, StringMap(root, "descriptions"), Contributes(root), storeSchemaVersion);
        }
    }

    private static Dictionary<string, IReadOnlyList<string>> Contributes(JsonElement root)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (!root.TryGetProperty("contributes", out var contributes))
            return result;
        if (contributes.ValueKind != JsonValueKind.Object)
            throw new AddonManifestException("contributes is not an object.");
        foreach (var property in contributes.EnumerateObject())
        {
            if (!AddonContributes.All.Contains(property.Name))
                throw new AddonManifestException($"contributes has the unknown key '{property.Name}' (known: {string.Join(", ", AddonContributes.All.Order(StringComparer.Ordinal))}).");
            if (property.Value.ValueKind != JsonValueKind.Array || property.Value.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.String))
                throw new AddonManifestException($"contributes.{property.Name} is not an array of strings.");
            result[property.Name] = [.. property.Value.EnumerateArray().Select(v => v.GetString()!)];
        }
        return result;
    }

    private static Dictionary<string, string> StringMap(JsonElement root, string name)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!root.TryGetProperty(name, out var map))
            return result;
        if (map.ValueKind != JsonValueKind.Object || map.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.String))
            throw new AddonManifestException($"{name} is not an object of texts by language.");
        foreach (var property in map.EnumerateObject())
            result[property.Name] = property.Value.GetString()!;
        return result;
    }

    private static string RequiredString(JsonElement element, string name, string? label = null)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new AddonManifestException($"{label ?? name} is missing or not a text.");
        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new AddonManifestException($"{name} is not a text.");
        return value.GetString();
    }
}
