using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;

namespace Snugshelf.Import.Matching;

/// <summary>Ein Suchschlüssel des Abbilds, gespeichert als <c>ImportSourceItemKey</c>.</summary>
public sealed record SearchKey(string Provider, string Value);

/// <summary>
/// Das Quell-Abbild eines Quell-Items, wie es in <c>ImportSourceItem</c> steht (D40): Eingabe der Matching-Funktion
/// für Lauf und Neuabgleich (IMPORT „Matching“, nur eine Matching-Logik).
/// </summary>
/// <param name="SourcePath">Vergleichsschlüssel nach <see cref="SourcePaths.Key"/>.</param>
public sealed record SourceSnapshot(
    string SourceLibraryKey,
    ItemKind Kind,
    IReadOnlyDictionary<string, string> ExternalIds,
    SourceEpisode? Episode,
    string? SourcePath)
{
    public static SourceSnapshot From(SourceItem item, SourcePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new(item.LibraryKey, item.Kind, item.ExternalIds, item.Episode,
            item.Path is { Length: > 0 } path ? SourcePaths.Key(path, platform) : null);
    }

    /// <summary>
    /// Suchschlüssel für <c>ImportSourceItemKey</c> (DATA_MODEL, D48): je eigene externe ID <c>(provider, wert)</c>, bei
    /// Episoden dazu <c>show-&lt;provider&gt;</c> mit <c>&lt;Serien-ID&gt;:&lt;Staffel&gt;:&lt;Episode&gt;:&lt;Ordnung&gt;</c>.
    /// Ohne abbildbare Ordnung keine Serien-Schlüssel (Treffer nur über eigene IDs oder Pfad, sonst <c>Conflict</c>).
    /// Provider in Kleinbuchstaben, sortiert, ohne Duplikate.
    /// </summary>
    public IReadOnlyList<SearchKey> SearchKeys()
    {
        var found = new SortedSet<(string Provider, string Value)>();
        foreach (var (provider, value) in ExternalIds)
        {
            if (value is { Length: > 0 })
                found.Add((provider.ToLowerInvariant(), value));
        }
        if (Episode is { Ordering: { Length: > 0 } ordering } episode)
        {
            foreach (var (provider, value) in episode.ShowExternalIds)
            {
                if (value is { Length: > 0 })
                {
                    found.Add(("show-" + provider.ToLowerInvariant(),
                        $"{value}:{SourcePaths.Invariant(episode.Season)}:{SourcePaths.Invariant(episode.Episode)}:{ordering}"));
                }
            }
        }
        return [.. found.Select(k => new SearchKey(k.Provider, k.Value))];
    }

    /// <summary>
    /// <c>IdentityHash</c>: SHA-256 (hex) über Bibliothek, Art, Suchschlüssel und Pfad in fester Form. Gleiches Abbild →
    /// gleicher Hash, unabhängig von der Reihenfolge der IDs.
    /// </summary>
    public string IdentityHash()
    {
        var canonical = JsonSerializer.Serialize(new
        {
            library = SourceLibraryKey,
            kind = Kind.ToString(),
            keys = SearchKeys().Select(k => k.Provider + "=" + k.Value).ToArray(),
            path = SourcePath,
            unmappedOrdering = Episode is { Ordering: null },
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary><c>ImportSourceItem.SourceExternalIds</c> als JSON (nur Anzeige und Export, nie gefiltert).</summary>
    public string ExternalIdsJson() => JsonSerializer.Serialize(new { ids = ExternalIds, episode = Episode });
}
