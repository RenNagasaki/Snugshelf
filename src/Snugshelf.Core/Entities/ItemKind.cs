using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Core.Entities;

/// <summary>
/// What an item is: a lowercase name a library type registers (D165, <c>IItemKinds</c>). Stored as text in
/// <c>Item.Kind</c> and written as that text in every JSON. <see cref="Parse"/> and <see cref="TryParse"/> check the name
/// rule (registration, API input); <see cref="FromStored"/> does not, so rows of an unregistered kind still load.
/// </summary>
[JsonConverter(typeof(ItemKindJsonConverter))]
public readonly record struct ItemKind : IComparable<ItemKind>
{
    public const int MaxLength = 32;

    private ItemKind(string value) => Value = value;

    public string Value { get; }

    /// <summary>
    /// The name rule <c>^[a-z0-9][a-z0-9-]{0,31}$</c>: lowercase ASCII letters, digits and hyphens, not starting with a
    /// hyphen, at most <see cref="MaxLength"/> characters.
    /// </summary>
    public static bool IsValidName([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength || value[0] == '-')
            return false;
        foreach (var c in value)
        {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))
                return false;
        }
        return true;
    }

    public static ItemKind Parse(string value) =>
        TryParse(value, out var kind)
            ? kind
            : throw new FormatException($"'{value}' is not a valid item kind name (lowercase letters, digits and hyphens, at most {MaxLength}).");

    public static bool TryParse([NotNullWhen(true)] string? value, out ItemKind kind)
    {
        kind = IsValidName(value) ? new ItemKind(value) : default;
        return kind.Value is not null;
    }

    /// <summary>A stored or serialized value as it is, without the name rule (EF, JSON read).</summary>
    public static ItemKind FromStored(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return new ItemKind(value);
    }

    public int CompareTo(ItemKind other) => string.CompareOrdinal(Value, other.Value);

    public override string ToString() => Value ?? "";
}

/// <summary>Writes <see cref="ItemKind.Value"/> and reads any non-empty string unchecked, independent of enum converters.</summary>
public sealed class ItemKindJsonConverter : JsonConverter<ItemKind>
{
    public override ItemKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || reader.GetString() is not { Length: > 0 } value)
            throw new JsonException("An item kind is a non-empty string.");
        return ItemKind.FromStored(value);
    }

    public override void Write(Utf8JsonWriter writer, ItemKind value, JsonSerializerOptions options)
    {
        if (value.Value is null)
            throw new JsonException("The default item kind has no value.");
        writer.WriteStringValue(value.Value);
    }

    public override ItemKind ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetString() is { Length: > 0 } value ? ItemKind.FromStored(value) : throw new JsonException("An item kind is a non-empty string.");

    public override void WriteAsPropertyName(Utf8JsonWriter writer, ItemKind value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.Value ?? throw new JsonException("The default item kind has no value."));
}
