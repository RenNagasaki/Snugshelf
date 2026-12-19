using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Metadata;

/// <summary>
/// Parameter von <c>metadata-refresh</c> (Ziel = Bibliothek oder Item). Ohne <see cref="ItemIds"/> bei Ziel Bibliothek:
/// alle nicht entfernten Items der obersten Ebene. <see cref="OrderingChanged"/>: Die Episodenordnung hat sich geändert
/// (D48), nach Erfolg folgt <c>ItemIdentityChanged</c> für alle Episoden, sonst eine <c>AdminNotice</c>.
/// </summary>
public sealed record MetadataRefreshJobParameters(IReadOnlyList<Guid>? ItemIds = null, bool OrderingChanged = false)
{
    /// <summary>
    /// Zwei wartende Aufträge zu einem: ohne Item-Liste gewinnt, sonst die Vereinigung, <see cref="OrderingChanged"/> bleibt
    /// gesetzt. Mehr als <see cref="JobParameterLimits.MaxIds"/> Items werden zur ganzen Bibliothek.
    /// </summary>
    public static MetadataRefreshJobParameters Merge(MetadataRefreshJobParameters queued, MetadataRefreshJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        var ordering = queued.OrderingChanged || incoming.OrderingChanged;
        if (queued.ItemIds is null || incoming.ItemIds is null)
            return new MetadataRefreshJobParameters(null, ordering);
        return ForItems([.. queued.ItemIds.Union(incoming.ItemIds)]) with { OrderingChanged = ordering };
    }

    /// <summary>Refresh dieser Items, mehr als <see cref="JobParameterLimits.MaxIds"/> werden zur ganzen Bibliothek.</summary>
    public static MetadataRefreshJobParameters ForItems(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return new(itemIds.Count > JobParameterLimits.MaxIds ? null : [.. itemIds]);
    }

    public static string MergeJson(string queued, string incoming) =>
        JsonSerializer.Serialize(Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static MetadataRefreshJobParameters Read(string json) =>
        JsonSerializer.Deserialize<MetadataRefreshJobParameters>(json, JobJson.Options) ?? new MetadataRefreshJobParameters();
}

/// <summary>Parameter von <c>item-purge</c> (Ziel = Item): der auslösende Admin fürs Sicherheits-Audit.</summary>
public sealed record ItemPurgeJobParameters(Guid ActorId);

/// <summary>Eine abgelehnte Einstellung, wird 400 mit <see cref="Code"/>.</summary>
public sealed record SettingsError(string Code, string Message);

/// <summary>
/// Prüft die Einstellungen in <c>Library.Settings</c> und <c>Item.ExtraJson</c>, die das Metadaten-Modul auswertet
/// (D48: <c>EpisodeOrdering</c> nur mit Werten, die ein Provider meldet, <c>FileNumbering</c> als Paar
/// <c>&lt;anbieter&gt;.&lt;typ&gt;</c>). Der Kern ruft alle registrierten Prüfer, kennt die Schlüssel aber nicht.
/// </summary>
public interface ISettingsValidator
{
    SettingsError? ValidateLibrarySettings(string libraryType, JsonObject settings);

    SettingsError? ValidateItemSettings(ItemKind kind, JsonObject extra);
}

/// <summary>Dateien im Bilder-Cache (<c>/cache/images</c>). Der Purger löscht sie nach dem Commit (D53).</summary>
public interface IImageFiles
{
    /// <summary>Löscht die Dateien zu den relativen Pfaden aus <c>ItemImage.Path</c> samt ihren erzeugten Größen. Fehler nur ins Log.</summary>
    void Delete(IEnumerable<string> relativePaths);
}

/// <summary>Fehlercodes rund um Items (ARCHITECTURE §7 „Items“, D53).</summary>
public static class ItemErrors
{
    public const string NotFound = "item.not_found";
    public const string NotRemoved = "item.not_removed";
    public const string PurgeRequired = "item.purge_required";
    public const string OrderingUnavailable = "item.ordering_unavailable";
    public const string SettingInvalid = "item.setting_invalid";
    public const string FieldInvalid = "item.field_invalid";
    public const string MatchInvalid = "item.match_invalid";
}

/// <summary>
/// Feste Felder (ARCHITECTURE §5 „Feste Felder“): JSON-Liste in <c>Item.LockedFields</c>. Was ein Admin per
/// <c>PATCH /items/{id}</c> setzt, steht danach hier, und der Refresh überschreibt es nicht. <see cref="ExternalIds"/>
/// setzt der Fix-Match: Dann sucht der Refresh nicht neu.
/// </summary>
public static class LockedFields
{
    public const string Title = "title";
    public const string SortTitle = "sortTitle";
    public const string OriginalTitle = "originalTitle";
    public const string Year = "year";
    public const string ReleaseDate = "releaseDate";
    public const string Summary = "summary";
    public const string Rating = "rating";
    public const string ContentRating = "contentRating";
    public const string Genres = "genres";
    public const string Tags = "tags";
    public const string ExternalIds = "externalIds";

    public static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        Title, SortTitle, OriginalTitle, Year, ReleaseDate, Summary, Rating, ContentRating, Genres, Tags, ExternalIds,
    };

    public static SortedSet<string> Read(string? json)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return result;
        try
        {
            if (JsonNode.Parse(json) is JsonArray array)
            {
                foreach (var node in array)
                {
                    if (node?.GetValueKind() == JsonValueKind.String && node.GetValue<string>() is { Length: > 0 } field)
                        result.Add(field);
                }
            }
        }
        catch (JsonException)
        {
            // Kaputte Liste gilt als leer, der nächste PATCH schreibt sie neu.
        }
        return result;
    }

    public static string Write(IEnumerable<string> fields) =>
        JsonSerializer.Serialize(fields.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
}
