using System.Text.Json;
using System.Text.RegularExpressions;

namespace Snugshelf.Server.Users;

/// <summary>
/// Keys of the own sidebar order (D150): defined by the clients, opaque to the server. At most <see cref="MaxKeys"/>
/// distinct keys of 1 to <see cref="MaxKeyLength"/> characters, lower-case ASCII letters, digits and <c>:._-</c>.
/// </summary>
public static partial class SidebarOrderRules
{
    public const int MaxKeys = 200;

    /// <summary>Fits a prefixed addon key such as <c>addon:&lt;addonId&gt;:&lt;key&gt;</c> (D168 (10)).</summary>
    public const int MaxKeyLength = 200;

    [GeneratedRegex("^[a-z0-9][a-z0-9:._-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    /// <summary>The error text for an invalid order, <c>null</c> when valid.</summary>
    public static string? Validate(IReadOnlyList<string?>? order)
    {
        if (order is null)
            return "order is required (an empty list restores the default order).";
        if (order.Count > MaxKeys)
            return $"order holds at most {MaxKeys} keys.";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in order)
        {
            if (key is null || key.Length == 0 || key.Length > MaxKeyLength || !KeyPattern().IsMatch(key))
                return $"Every key has 1 to {MaxKeyLength} characters of a-z, 0-9 and ':._-', starting with a letter or digit.";
            if (!seen.Add(key))
                return $"The key '{key}' occurs twice.";
        }
        return null;
    }

    public static string? Serialize(IReadOnlyList<string> order) => order.Count == 0 ? null : JsonSerializer.Serialize(order);

    /// <summary>The stored order, empty for <c>null</c> or a value that is no string array.</summary>
    public static IReadOnlyList<string> Read(string? json)
    {
        if (string.IsNullOrEmpty(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) is { } keys && keys.All(k => k is not null) ? keys : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
