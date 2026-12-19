using System.Globalization;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;

namespace Snugshelf.Core.Playback;

/// <summary>
/// Parameter von <c>trickplay</c> (D126). Ziel = Bibliothek, ohne Ziel alle Bibliotheken (nächtliche Kette). Ohne
/// <see cref="ItemIds"/> alle Filme und Episoden, <see cref="Force"/> baut auch vorhandene und gemerkte Fehlschläge neu.
/// </summary>
public sealed record TrickplayJobParameters(IReadOnlyList<Guid>? ItemIds = null, bool Force = false)
{
    /// <summary>Zwei wartende Aufträge zu einem: ohne Item-Liste gewinnt, <see cref="Force"/> bleibt gesetzt.</summary>
    public static TrickplayJobParameters Merge(TrickplayJobParameters queued, TrickplayJobParameters incoming)
    {
        ArgumentNullException.ThrowIfNull(queued);
        ArgumentNullException.ThrowIfNull(incoming);
        var force = queued.Force || incoming.Force;
        if (queued.ItemIds is null || incoming.ItemIds is null)
            return new TrickplayJobParameters(null, force);
        return ForItems([.. queued.ItemIds.Union(incoming.ItemIds)]) with { Force = force };
    }

    /// <summary>Diese Items, mehr als <see cref="JobParameterLimits.MaxIds"/> werden zur ganzen Bibliothek.</summary>
    public static TrickplayJobParameters ForItems(IReadOnlyCollection<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        return new(itemIds.Count > JobParameterLimits.MaxIds ? null : [.. itemIds]);
    }

    public static string MergeJson(string queued, string incoming) =>
        JsonSerializer.Serialize(Merge(Read(queued), Read(incoming)), JobJson.Options);

    private static TrickplayJobParameters Read(string json) =>
        JsonSerializer.Deserialize<TrickplayJobParameters>(json, JobJson.Options) ?? new TrickplayJobParameters();
}

/// <summary>Zähler von <c>trickplay</c> in <c>Job.Result</c> (D126).</summary>
public static class TrickplayCounters
{
    public const string Created = "trickplay.created";
    public const string Failed = "trickplay.failed";
    public const string Skipped = "trickplay.skipped";
}

/// <summary>Kennung der Quelle in <see cref="MediaVersion.TrickplaySource"/>: Datei-ID, Größe und mtime.</summary>
public static class TrickplaySources
{
    public const int MaxLength = 100;

    public static string Of(MediaFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Create(CultureInfo.InvariantCulture, $"{file.Id:N}:{file.Size}:{file.MTime.UtcTicks}");
    }
}

/// <summary>Antwort von <c>GET /items/{id}/previews</c> (D126): signierte relative URLs der Vorschaubilder in Reihenfolge, leer ohne.</summary>
public sealed record PreviewsView(IReadOnlyList<string> Urls);
