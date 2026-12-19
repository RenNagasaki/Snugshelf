using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// A dot path into the bound entry (VIEWS.md 4.3), for example <c>userState.watched</c>: 1 to 8 segments of letters,
/// digits and <c>_</c>. Serialized as the plain path string.
/// </summary>
[JsonConverter(typeof(BindingPathConverter))]
public sealed record BindingPath
{
    public const int MaxSegments = 8;

    /// <exception cref="ArgumentException">The path is empty, has more than 8 segments or a segment outside <c>[A-Za-z0-9_]+</c>.</exception>
    public BindingPath(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!IsValid(value))
            throw new ArgumentException($"A binding path is 1 to {MaxSegments} dot-separated segments of [A-Za-z0-9_]+: '{value}'.", nameof(value));
        Value = value;
    }

    public string Value { get; }

    public IReadOnlyList<string> Segments => Value.Split('.');

    public static bool IsValid(string? value)
    {
        if (value is null)
            return false;
        var segments = value.Split('.');
        return segments.Length <= MaxSegments && segments.All(s => s.Length > 0 && s.All(IsSegmentChar));
    }

    public override string ToString() => Value;

    public static implicit operator BindingPath(string value) => new(value);

    private static bool IsSegmentChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}

internal sealed class BindingPathConverter : JsonConverter<BindingPath>
{
    public override BindingPath Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new JsonException("A binding path is a string.");
        var value = reader.GetString()!;
        return ViewJsonErrors.Wrap(() => new BindingPath(value));
    }

    public override void Write(Utf8JsonWriter writer, BindingPath value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);
}
