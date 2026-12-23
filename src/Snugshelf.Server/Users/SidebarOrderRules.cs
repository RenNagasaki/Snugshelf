using System.Text.Json;
using System.Text.RegularExpressions;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Problems;
using Snugshelf.Server.Http;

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

    /// <summary>The refusal of an invalid order (field <c>order</c>), <c>null</c> when valid.</summary>
    public static SettingsError? Validate(IReadOnlyList<string?>? order)
    {
        if (order is null)
            return Refused("order is required (an empty list restores the default order).", ProblemText.Of("problems.request.invalid.users_sidebar_order_required"));
        if (order.Count > MaxKeys)
            return Refused($"order holds at most {MaxKeys} keys.", ProblemText.Of("problems.request.invalid.users_sidebar_order_count", ("max", MaxKeys)));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in order)
        {
            if (key is null || key.Length == 0 || key.Length > MaxKeyLength || !KeyPattern().IsMatch(key))
                return Refused($"Every key has 1 to {MaxKeyLength} characters of a-z, 0-9 and ':._-', starting with a letter or digit.",
                    ProblemText.Of("problems.request.invalid.users_sidebar_order_key"));
            if (!seen.Add(key))
                return Refused($"The key '{key}' occurs twice.", ProblemText.Of("problems.request.invalid.users_sidebar_order_twice"));
        }
        return null;
    }

    private static SettingsError Refused(string message, ProblemText text) =>
        new(ProblemCodes.BadRequest, message, text, new ProblemField("order", text));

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
