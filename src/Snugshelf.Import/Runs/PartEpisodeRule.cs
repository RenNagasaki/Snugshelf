using System.Text.Json;

namespace Snugshelf.Import.Runs;

/// <summary>Ein gematchtes Episoden-Quell-Item für <see cref="PartEpisodeRule"/>.</summary>
/// <param name="ByNumbers">Staffel und Episode der Quelle gleich den Nummern des Episoden-Items.</param>
public sealed record PartCandidate(string SourceItemKey, string SourceLibraryKey, Guid ItemId, bool ByNumbers, int? EpisodeNumber);

/// <summary>
/// Doppelfolgen zählen einmal (D97): Treffen mehrere Quell-Items derselben Quell-Bibliothek dasselbe Episoden-Item (Plex legt
/// für <c>S01E23-E24</c> zwei Episoden an, Snugshelf ein Item), zählt nur das Haupt-Quell-Item: das über die Nummern
/// getroffene, sonst das mit der kleinsten Episodennummer (dann Schlüssel ordinal). Die übrigen sind Teile: <c>Matched</c>
/// mit Offset 0, ihre Plays bleiben geparkt, sie stehen nicht in <c>UnmatchedItems</c>. Öffentlich für <c>m35-rematch</c>.
/// </summary>
public static class PartEpisodeRule
{
    /// <summary>Die <c>SourceItemKey</c>s der Teile (nicht der Haupt-Quell-Items).</summary>
    public static IReadOnlySet<string> Parts(IEnumerable<PartCandidate> matchedEpisodes)
    {
        ArgumentNullException.ThrowIfNull(matchedEpisodes);
        var parts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in matchedEpisodes.GroupBy(c => (c.SourceLibraryKey, c.ItemId)).Where(g => g.Count() > 1))
        {
            var primary = group.OrderByDescending(c => c.ByNumbers).ThenBy(c => c.EpisodeNumber ?? int.MaxValue)
                .ThenBy(c => c.SourceItemKey, StringComparer.Ordinal).First();
            foreach (var candidate in group.Where(c => !ReferenceEquals(c, primary)))
                parts.Add(candidate.SourceItemKey);
        }
        return parts;
    }

    /// <summary>Staffel und Episode aus <c>ImportSourceItem.SourceExternalIds</c> (Form von <c>SourceSnapshot.ExternalIdsJson</c>).</summary>
    public static (int Season, int Episode)? NumbersOf(string sourceExternalIdsJson)
    {
        ArgumentNullException.ThrowIfNull(sourceExternalIdsJson);
        try
        {
            using var document = JsonDocument.Parse(sourceExternalIdsJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("episode", out var episode) && episode.ValueKind == JsonValueKind.Object
                && Number(episode, "Season") is { } season && Number(episode, "Episode") is { } number)
                return (season, number);
        }
        catch (JsonException)
        {
        }
        return null;
    }

    private static int? Number(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.TryGetInt32(out var value))
                return value;
        }
        return null;
    }
}
