using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Snugshelf.Server.Views.Enrichment;

/// <summary>
/// Tolerant reads of serialized model fields: values parsed from bytes and values a view builder created from CLR
/// values (a <see cref="Guid"/>, an enum as text) read the same, numbers may come as JSON strings.
/// </summary>
internal static class JsonRead
{
    public static string? String(JsonObject entry, string name) => String(entry[name]);

    public static string? String(JsonNode? node)
    {
        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String)
            return null;
        return value.TryGetValue<string>(out var text) ? text : JsonSerializer.Deserialize<string>(value.ToJsonString());
    }

    public static double? Number(JsonObject entry, string name)
    {
        if (entry[name] is not JsonValue value)
            return null;
        return value.GetValueKind() switch
        {
            JsonValueKind.Number => double.Parse(value.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture),
            JsonValueKind.String when double.TryParse(String(value), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null,
        };
    }

    public static long? Long(JsonObject entry, string name) => Number(entry, name) is { } number ? (long)number : null;

    public static bool Bool(JsonObject entry, string name) =>
        entry[name] is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    public static DateTimeOffset? Time(JsonObject entry, string name) =>
        DateTimeOffset.TryParse(String(entry, name), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;

    public static DateOnly? Date(JsonObject entry, string name) =>
        DateOnly.TryParseExact(String(entry, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static JsonObject? Object(JsonObject entry, string name) => entry[name] as JsonObject;

    /// <summary>The objects of an array field; other elements are skipped.</summary>
    public static IEnumerable<JsonObject> Objects(JsonObject entry, string name) =>
        entry[name] is JsonArray array ? array.OfType<JsonObject>() : [];

    public static bool Is(JsonObject entry, string name, string value) =>
        string.Equals(String(entry, name), value, StringComparison.OrdinalIgnoreCase);
}
