using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Snugshelf.Server.Views.Catalogue;

/// <summary>
/// Normal form and hash of a catalogue (VIEWS.md 6.2): blocks sorted by type with their versions merged ascending,
/// engines sorted by type and version with the features of equal entries merged, every string list sorted and distinct,
/// canonical JSON without whitespace; the hash is the lowercase hex SHA-256 of its UTF-8 bytes. Two equivalent
/// documents in any order give the same hash.
/// </summary>
public static class ClientCatalogueNormalizer
{
    private static readonly JsonSerializerOptions Canonical = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static ClientCatalogueDocument Normalize(ClientCatalogueDocument catalogue)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        var blocks = catalogue.Blocks
            .GroupBy(b => b.Type, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ClientCatalogueBlock(g.Key, [.. g.SelectMany(b => b.V).Distinct().Order()]))
            .ToList();
        var engines = catalogue.Engines
            .GroupBy(e => (e.Type, e.V))
            .OrderBy(g => g.Key.Type, StringComparer.Ordinal).ThenBy(g => g.Key.V)
            .Select(g => new ClientCatalogueEngine(g.Key.Type, g.Key.V, SortedSet(g.SelectMany(e => e.Features))))
            .ToList();
        var capabilities = catalogue.Capabilities with
        {
            Input = SortedSet(catalogue.Capabilities.Input),
            Languages = SortedSet(catalogue.Capabilities.Languages),
        };
        return new ClientCatalogueDocument(
            catalogue.Client, [.. catalogue.Formats.Distinct().Order()], blocks, engines, SortedSet(catalogue.Icons), capabilities);
    }

    /// <summary>Canonical JSON of an already normalized catalogue.</summary>
    public static string ToJson(ClientCatalogueDocument normalized) => JsonSerializer.Serialize(normalized, Canonical);

    /// <summary>Reads a stored catalogue (<see cref="ToJson"/>).</summary>
    public static ClientCatalogueDocument FromJson(string json) =>
        JsonSerializer.Deserialize<ClientCatalogueDocument>(json, Canonical) ?? throw new JsonException("The stored catalogue is null.");

    public static string Hash(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>Whether <paramref name="value"/> has the shape of a hash (64 lowercase hex digits).</summary>
    public static bool IsHash(string? value) =>
        value is { Length: Core.Entities.ClientCatalogue.HashLength } && value.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    private static List<string> SortedSet(IEnumerable<string> values) => [.. values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
