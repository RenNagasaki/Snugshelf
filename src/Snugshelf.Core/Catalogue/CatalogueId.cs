using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Snugshelf.Core.Catalogue;

/// <summary>
/// A title of a catalogue provider that need not be an item (ADDONS.md 6.3): provider id plus key, written
/// <c>&lt;provider&gt;:&lt;key&gt;</c> (<c>tmdb:603</c>) in every JSON and route. The provider id equals
/// <c>ExternalId.Provider</c> of the same provider, so a title joins its items over <c>ExternalId</c>. Every valid id is a
/// valid path segment. Stored as two columns (provider, key); <see cref="FromStored"/> loads them without the rule.
/// </summary>
[JsonConverter(typeof(CatalogueIdJsonConverter))]
public readonly record struct CatalogueId
{
    public const int MaxProviderLength = 32;

    public const int MaxKeyLength = 200;

    /// <summary>The rule of <see cref="TryParse"/> as a regular expression (OpenAPI <c>pattern</c>).</summary>
    public const string Pattern = "^[a-z0-9][a-z0-9.-]{0,31}:[A-Za-z0-9._~:-]{1,200}$";

    private CatalogueId(string provider, string key) => (Provider, Key) = (provider, key);

    public string Provider { get; }

    public string Key { get; }

    /// <summary>Provider 1 to 32 characters of <c>[a-z0-9.-]</c>, not starting with <c>.</c> or <c>-</c>.</summary>
    public static bool IsValidProvider([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxProviderLength || value[0] is '.' or '-')
            return false;
        foreach (var c in value)
        {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-'))
                return false;
        }
        return true;
    }

    /// <summary>Key 1 to 200 characters of <c>[A-Za-z0-9._~:-]</c>.</summary>
    public static bool IsValidKey([NotNullWhen(true)] string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxKeyLength)
            return false;
        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '~' or ':' or '-'))
                return false;
        }
        return true;
    }

    public static bool TryCreate([NotNullWhen(true)] string? provider, [NotNullWhen(true)] string? key, out CatalogueId id)
    {
        id = IsValidProvider(provider) && IsValidKey(key) ? new CatalogueId(provider, key) : default;
        return id.Provider is not null;
    }

    public static CatalogueId Create(string provider, string key) =>
        TryCreate(provider, key, out var id)
            ? id
            : throw new FormatException($"'{provider}' and '{key}' do not form a valid catalogue id.");

    /// <summary>Splits at the first <c>:</c>, so <c>a:b:c</c> is provider <c>a</c> with key <c>b:c</c>.</summary>
    public static bool TryParse([NotNullWhen(true)] string? value, out CatalogueId id)
    {
        id = default;
        var colon = value?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        return colon > 0 && TryCreate(value![..colon], value[(colon + 1)..], out id);
    }

    public static CatalogueId Parse(string value) =>
        TryParse(value, out var id)
            ? id
            : throw new FormatException($"'{value}' is not a valid catalogue id (<provider>:<key>).");

    /// <summary>Stored columns as they are, without the rule (rows written before a rule change still load).</summary>
    public static CatalogueId FromStored(string provider, string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(key);
        return new CatalogueId(provider, key);
    }

    /// <summary>Like <see cref="FromStored"/>, <c>null</c> when either column is empty.</summary>
    public static CatalogueId? FromStoredOrNull(string? provider, string? key) =>
        string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(key) ? null : new CatalogueId(provider, key);

    public override string ToString() => Provider is null ? "" : Provider + ":" + Key;
}

/// <summary>Writes <c>&lt;provider&gt;:&lt;key&gt;</c> and reads it with the rule of <see cref="CatalogueId.TryParse"/>.</summary>
public sealed class CatalogueIdJsonConverter : JsonConverter<CatalogueId>
{
    public override CatalogueId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && CatalogueId.TryParse(reader.GetString(), out var id)
            ? id
            : throw new JsonException("A catalogue id is a string <provider>:<key>.");

    public override void Write(Utf8JsonWriter writer, CatalogueId value, JsonSerializerOptions options)
    {
        if (value.Provider is null)
            throw new JsonException("The default catalogue id has no value.");
        writer.WriteStringValue(value.ToString());
    }
}
