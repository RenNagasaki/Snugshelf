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
    ImportItemKind Kind,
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
    /// Abbild aus einem gespeicherten <c>ImportSourceItem</c> (Neuabgleich ohne Quelle, D40): <c>SourceExternalIds</c> in der
    /// Form von <see cref="ExternalIdsJson"/>, <c>SourcePath</c> schon als Vergleichsschlüssel. Unlesbares JSON → ohne IDs.
    /// </summary>
    public static SourceSnapshot FromStored(string sourceLibraryKey, ImportItemKind kind, string sourceExternalIds, string? sourcePath)
    {
        ArgumentNullException.ThrowIfNull(sourceLibraryKey);
        StoredIds? stored = null;
        try
        {
            stored = JsonSerializer.Deserialize<StoredIds>(sourceExternalIds ?? "{}", StoredOptions);
        }
        catch (JsonException)
        {
        }
        var ids = stored?.Ids ?? new Dictionary<string, string>();
        var episode = stored?.Episode is { } e
            ? new SourceEpisode(e.ShowExternalIds ?? new Dictionary<string, string>(), e.Season, e.Episode, e.Numbering, e.Ordering)
            : null;
        return new(sourceLibraryKey, kind, ids, episode, sourcePath);
    }

    private static readonly JsonSerializerOptions StoredOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record StoredIds(Dictionary<string, string>? Ids, StoredEpisode? Episode);

    private sealed record StoredEpisode(Dictionary<string, string>? ShowExternalIds, int Season, int Episode, string? Numbering, string? Ordering);

    /// <summary>
    /// Suchschlüssel für <c>ImportSourceItemKey</c> (DATA_MODEL, D48, D93): je eigene externe ID <c>(provider, wert)</c>, bei
    /// Episoden dazu <c>show-&lt;provider&gt;</c> mit <c>&lt;Serien-ID&gt;:&lt;Staffel&gt;:&lt;Episode&gt;:&lt;Nummerierung&gt;</c>
    /// (<see cref="SourceEpisode.Numbering"/>, also <c>file</c> oder ein Paar). Ohne bekannte Nummerierung keine
    /// Serien-Schlüssel. Die eigenen IDs stehen immer drin, ob sie zählen, entscheidet der Matcher über
    /// <see cref="SourceEpisode.Ordering"/>. Provider in Kleinbuchstaben, sortiert, ohne Duplikate.
    /// </summary>
    public IReadOnlyList<SearchKey> SearchKeys()
    {
        var found = new SortedSet<(string Provider, string Value)>();
        foreach (var (provider, value) in ExternalIds)
        {
            if (value is { Length: > 0 })
                found.Add((provider.ToLowerInvariant(), value));
        }
        if (Episode is { Numbering: { Length: > 0 } numbering } episode)
        {
            foreach (var (provider, value) in episode.ShowExternalIds)
            {
                if (value is { Length: > 0 })
                {
                    found.Add(("show-" + provider.ToLowerInvariant(),
                        $"{value}:{SourcePaths.Invariant(episode.Season)}:{SourcePaths.Invariant(episode.Episode)}:{numbering}"));
                }
            }
        }
        return [.. found.Select(k => new SearchKey(k.Provider, k.Value))];
    }

    /// <summary>
    /// <c>IdentityHash</c>: SHA-256 (hex) über Bibliothek, Art, Suchschlüssel, Ordnung der eigenen Episoden-IDs und Pfad in
    /// fester Form. Gleiches Abbild → gleicher Hash, unabhängig von der Reihenfolge der IDs.
    /// </summary>
    public string IdentityHash()
    {
        var canonical = JsonSerializer.Serialize(new
        {
            library = SourceLibraryKey,
            kind = Kind.ToString(),
            keys = SearchKeys().Select(k => k.Provider + "=" + k.Value).ToArray(),
            path = SourcePath,
            ordering = Episode is null ? null : Episode.Ordering ?? "",
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    /// <summary><c>ImportSourceItem.SourceExternalIds</c> als JSON (nur Anzeige und Export, nie gefiltert).</summary>
    public string ExternalIdsJson() => JsonSerializer.Serialize(new { ids = ExternalIds, episode = Episode });
}
