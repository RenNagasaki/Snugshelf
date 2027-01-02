using System.Globalization;
using System.Text.Json;

namespace Snugshelf.Addons.Plex;

/// <summary>
/// Reads the loosely typed Plex answers (numbers as text or as numbers). A value of another type or out of range is no value,
/// never an exception.
/// </summary>
internal static class PlexJson
{
    private static readonly long MinSeconds = DateTimeOffset.MinValue.ToUnixTimeSeconds();
    private static readonly long MaxSeconds = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    public static string? Str(JsonElement e, string name)
    {
        if (Value(e, name) is not { } v)
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetRawText();
        if (v.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return v.GetString();
        }
        catch (InvalidOperationException)
        {
            // An escaped half of a surrogate pair is valid JSON but no text.
            return null;
        }
    }

    public static long? Long(JsonElement e, string name)
    {
        if (Value(e, name) is not { } v)
            return null;
        if (v.ValueKind != JsonValueKind.Number)
            return long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        if (v.TryGetInt64(out var number))
            return number;
        return v.TryGetDouble(out var d) && d is >= long.MinValue and < long.MaxValue ? (long)Math.Floor(d) : null;
    }

    /// <summary>A whole number that fits an <see cref="int"/>, else <c>null</c>.</summary>
    public static int? Int(JsonElement e, string name) =>
        Long(e, name) is { } number and >= int.MinValue and <= int.MaxValue ? (int)number : null;

    /// <summary>A number of times: 0 when missing or negative, at most <see cref="int.MaxValue"/>.</summary>
    public static int Count(JsonElement e, string name) => (int)Math.Clamp(Long(e, name) ?? 0, 0, int.MaxValue);

    public static double? Double(JsonElement e, string name)
    {
        if (Value(e, name) is not { } v)
            return null;
        var read = v.ValueKind == JsonValueKind.Number
            ? v.TryGetDouble(out var number)
            : double.TryParse(Str(e, name), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
        return read && double.IsFinite(number) ? number : null;
    }

    /// <summary>A time in Unix seconds, <c>null</c> when it is out of range.</summary>
    public static DateTimeOffset? Time(JsonElement e, string name) => Long(e, name) is { } seconds ? TimeOf(seconds) : null;

    /// <summary>Unix seconds as a time, <c>null</c> outside the years 1 to 9999.</summary>
    public static DateTimeOffset? TimeOf(long seconds) =>
        seconds >= MinSeconds && seconds <= MaxSeconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    public static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        Value(e, name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];

    public static JsonElement? Object(JsonElement e, string name) =>
        Value(e, name) is { ValueKind: JsonValueKind.Object } v ? v : null;

    /// <summary>The value of a setting in <c>Setting[]</c> (library) or <c>Preferences.Setting[]</c> (show).</summary>
    public static string? Setting(IEnumerable<JsonElement> settings, string id, bool fallbackToDefault)
    {
        foreach (var setting in settings)
        {
            if (Str(setting, "id") != id)
                continue;
            var value = Str(setting, "value");
            return string.IsNullOrEmpty(value) && fallbackToDefault ? Str(setting, "default") : value;
        }
        return null;
    }

    private static JsonElement? Value(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : null;
}
