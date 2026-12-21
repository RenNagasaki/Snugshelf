using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.Core.Metadata.Providers;

/// <summary>
/// The library setting keys the core reads for every library type (D169 (4)): stored in PascalCase whatever the type,
/// while the keys of an addon type's own settings stay as sent. Their impact is a core impact applied next to the
/// type's own (<see cref="ICoreSettingsImpact"/>).
/// </summary>
public static class CoreLibrarySettings
{
    /// <summary>The ordered metadata provider ids of the library (a JSON array of strings); absent = the type's default.</summary>
    public const string MetadataProviders = "MetadataProviders";

    /// <summary>The metadata language of the library (<c>de-DE</c>); absent = the server's.</summary>
    public const string Language = "Language";

    public static IReadOnlyList<string> Keys { get; } =
        [MetadataProviders, EpisodeOrderingRules.EpisodeOrderingKey, EpisodeOrderingRules.FileNumberingKey, Language];

    /// <summary>
    /// The settings with canonical keys: every key with its first letter upper-cased for a built-in type
    /// (<paramref name="allKeys"/>), only the core keys for an addon type. Values are copied.
    /// </summary>
    public static JsonObject Canonicalize(JsonObject settings, bool allKeys)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var result = new JsonObject();
        foreach (var (key, value) in settings)
        {
            var upper = key.Length == 0 ? key : char.ToUpperInvariant(key[0]) + key[1..];
            var canonical = allKeys || Keys.Contains(upper, StringComparer.Ordinal) ? upper : key;
            result[canonical] = value?.DeepClone();
        }
        return result;
    }

    /// <summary>
    /// The stored provider list: <c>null</c> when absent or not an array of strings (the type's default applies then), else
    /// the ids in order.
    /// </summary>
    public static IReadOnlyList<string>? ReadProviders(JsonObject? settings)
    {
        if (settings?[MetadataProviders] is not JsonArray array)
            return null;
        var ids = new List<string>(array.Count);
        foreach (var node in array)
        {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
                return null;
            ids.Add(value.GetValue<string>());
        }
        return ids;
    }

    /// <summary>Whether the provider lists of two settings differ (absent and absent are equal).</summary>
    public static bool ProvidersChanged(JsonObject? before, JsonObject? after)
    {
        var old = ReadProviders(before);
        var now = ReadProviders(after);
        return old is null || now is null ? (old is null) != (now is null) : !old.SequenceEqual(now, StringComparer.Ordinal);
    }

    /// <summary><c>Library.Settings</c> as an object; <c>null</c> when empty or not an object.</summary>
    public static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// The core's own consequence of changed library settings (D169 (4)), next to the type handler's identity impact: a
/// changed provider list refreshes the library, a changed episode ordering refreshes then rematches. Registered by
/// the metadata module; without one there is none.
/// </summary>
public interface ICoreSettingsImpact
{
    CoreSettingsImpact Of(string libraryType, JsonObject? oldSettings, JsonObject? newSettings);
}

/// <summary><see cref="Identity"/> combines with the type's impact (the stronger wins); <see cref="Refresh"/> enqueues a library refresh.</summary>
public sealed record CoreSettingsImpact(IdentityImpact Identity, bool Refresh)
{
    public static CoreSettingsImpact None { get; } = new(IdentityImpact.None, false);

    /// <summary>The stronger of two identity impacts: <see cref="IdentityImpact.RefreshThenRematch"/> over <see cref="IdentityImpact.Rematch"/> over none.</summary>
    public static IdentityImpact Stronger(IdentityImpact a, IdentityImpact b) =>
        a == IdentityImpact.RefreshThenRematch || b == IdentityImpact.RefreshThenRematch ? IdentityImpact.RefreshThenRematch
        : a == IdentityImpact.Rematch || b == IdentityImpact.Rematch ? IdentityImpact.Rematch
        : IdentityImpact.None;
}
