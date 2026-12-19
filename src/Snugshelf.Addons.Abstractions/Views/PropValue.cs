using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// A prop or action value (VIEWS.md 4.3): a <see cref="LiteralValue"/> (any JSON) or a <see cref="Binding"/>
/// (<c>{ "$bind": "&lt;path&gt;" }</c>). A JSON object with a <c>$bind</c> member is always read as a binding.
/// </summary>
[JsonConverter(typeof(PropValueConverter))]
public abstract class PropValue
{
    private protected PropValue()
    {
    }

    /// <summary>A literal; <c>null</c> is the JSON null.</summary>
    /// <exception cref="ArgumentException">The node is an object with a <c>$bind</c> member, which would read back as a binding.</exception>
    public static LiteralValue Literal(JsonNode? value) => new(value);

    public static Binding Bind(BindingPath path) => new(path);

    /// <summary>The literal string, or <c>null</c> when this is a binding or a literal of another JSON kind.</summary>
    public string? AsString() =>
        this is LiteralValue { Value: JsonValue v } && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

    public static implicit operator PropValue(string? value) => new LiteralValue(value is null ? null : JsonValue.Create(value));

    public static implicit operator PropValue(bool value) => new LiteralValue(JsonValue.Create(value));

    public static implicit operator PropValue(int value) => new LiteralValue(JsonValue.Create(value));

    public static implicit operator PropValue(long value) => new LiteralValue(JsonValue.Create(value));

    public static implicit operator PropValue(double value) => new LiteralValue(JsonValue.Create(value));

    public static implicit operator PropValue(decimal value) => new LiteralValue(JsonValue.Create(value));

    public static implicit operator PropValue(JsonNode? value) => new LiteralValue(value);

    public static implicit operator PropValue(BindingPath path) => new Binding(path);
}

/// <summary>A literal JSON value. The node is shared, not copied: treat it as read-only.</summary>
public sealed class LiteralValue : PropValue
{
    internal LiteralValue(JsonNode? value)
    {
        if (value is JsonObject o && o.ContainsKey(Binding.Member))
            throw new ArgumentException($"A literal object must not have a '{Binding.Member}' member.", nameof(value));
        Value = value;
    }

    public JsonNode? Value { get; }
}

/// <summary>A binding to a value of the bound entry, serialized as <c>{ "$bind": "&lt;path&gt;" }</c>.</summary>
public sealed class Binding : PropValue
{
    public const string Member = "$bind";

    public Binding(BindingPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Path = path;
    }

    public BindingPath Path { get; }
}

internal sealed class PropValueConverter : JsonConverter<PropValue>
{
    public override bool HandleNull => true;

    public override PropValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var node = JsonNode.Parse(ref reader);
        if (node is JsonObject o && o.TryGetPropertyValue(Binding.Member, out var path))
        {
            if (o.Count != 1 || path is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
                throw new JsonException($"A binding is an object with the single string member '{Binding.Member}'.");
            var value = v.GetValue<string>();
            return ViewJsonErrors.Wrap(() => new Binding(new BindingPath(value)));
        }

        return new LiteralValue(node);
    }

    public override void Write(Utf8JsonWriter writer, PropValue value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case Binding b:
                writer.WriteStartObject();
                writer.WriteString(Binding.Member, b.Path.Value);
                writer.WriteEndObject();
                break;
            case LiteralValue { Value: null }:
                writer.WriteNullValue();
                break;
            case LiteralValue l:
                l.Value.WriteTo(writer, options);
                break;
        }
    }
}

internal static class ViewJsonErrors
{
    public static T Wrap<T>(Func<T> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException e)
        {
            throw new JsonException(e.Message, e);
        }
    }
}
