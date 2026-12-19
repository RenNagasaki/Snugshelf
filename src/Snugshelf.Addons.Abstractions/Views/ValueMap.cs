using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Addons.Abstractions.Views;

/// <summary>
/// An immutable, ordered map of names to <see cref="PropValue"/>s: block <c>props</c>, engine <c>params</c> and call
/// <c>body</c>. Keeps the insertion order (and so the JSON order) and every member read, unknown ones included.
/// </summary>
[JsonConverter(typeof(ValueMapConverter))]
public sealed class ValueMap : IReadOnlyDictionary<string, PropValue>
{
    private readonly OrderedDictionary<string, PropValue> entries;

    /// <exception cref="ArgumentException">A name is empty or repeated, or a value is <c>null</c> (use a JSON null literal).</exception>
    public ValueMap(IEnumerable<KeyValuePair<string, PropValue>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        this.entries = new OrderedDictionary<string, PropValue>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            ArgumentException.ThrowIfNullOrEmpty(key, nameof(entries));
            if (value is null)
                throw new ArgumentException($"The value of '{key}' is null; use PropValue.Literal(null) for a JSON null.", nameof(entries));
            if (!this.entries.TryAdd(key, value))
                throw new ArgumentException($"The name '{key}' is repeated.", nameof(entries));
        }
    }

    public static ValueMap Empty { get; } = new([]);

    public static ValueMap Of(params ReadOnlySpan<(string Name, PropValue Value)> entries)
    {
        var list = new List<KeyValuePair<string, PropValue>>(entries.Length);
        foreach (var (name, value) in entries)
            list.Add(new(name, value));
        return new ValueMap(list);
    }

    public PropValue this[string key] => entries[key];

    public IEnumerable<string> Keys => entries.Keys;

    public IEnumerable<PropValue> Values => entries.Values;

    public int Count => entries.Count;

    public bool ContainsKey(string key) => entries.ContainsKey(key);

    public bool TryGetValue(string key, [MaybeNullWhen(false)] out PropValue value) => entries.TryGetValue(key, out value);

    /// <summary>A copy with <paramref name="name"/> set to <paramref name="value"/> (replaced in place or appended).</summary>
    public ValueMap With(string name, PropValue value)
    {
        var copy = entries.ToList();
        var index = entries.IndexOf(name);
        if (index >= 0)
            copy[index] = new(name, value);
        else
            copy.Add(new(name, value));
        return new ValueMap(copy);
    }

    /// <summary>A copy without <paramref name="name"/>; the same instance when it is absent.</summary>
    public ValueMap Without(string name) =>
        entries.ContainsKey(name) ? new ValueMap(entries.Where(e => e.Key != name)) : this;

    public IEnumerator<KeyValuePair<string, PropValue>> GetEnumerator() => entries.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class ValueMapConverter : JsonConverter<ValueMap>
{
    public override ValueMap Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("A value map is a JSON object.");
        var converter = (JsonConverter<PropValue>)options.GetConverter(typeof(PropValue));
        var entries = new List<KeyValuePair<string, PropValue>>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString()!;
            reader.Read();
            entries.Add(new(name, converter.Read(ref reader, typeof(PropValue), options)!));
        }

        return ViewJsonErrors.Wrap(() => new ValueMap(entries));
    }

    public override void Write(Utf8JsonWriter writer, ValueMap value, JsonSerializerOptions options)
    {
        var converter = (JsonConverter<PropValue>)options.GetConverter(typeof(PropValue));
        writer.WriteStartObject();
        foreach (var (name, entry) in value)
        {
            writer.WritePropertyName(name);
            converter.Write(writer, entry, options);
        }

        writer.WriteEndObject();
    }
}
