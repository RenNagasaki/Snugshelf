using System.Text.Json;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Paths;

namespace Snugshelf.Integrations.Arr;

/// <summary>Was ein Webhook-Aufruf bewirkt hat: vorgemerkte Teil-Scan-Ordner und ignorierte Pfade (außerhalb aller Bibliotheksordner).</summary>
public sealed record ArrWebhookOutcome(string EventType, int Folders, int Ignored);

/// <summary>
/// Wertet den Payload des Webhook-Connectors von Sonarr/Radarr aus (ARCHITECTURE §5). Felder geprüft gegen
/// <c>src/NzbDrone.Core/Notifications/Webhook/</c> beider Projekte (Branch <c>develop</c>, Stand 2026-11-20): <c>eventType</c>
/// als Text, Sonarr <c>series.path</c>, <c>episodeFile.path</c>, <c>deletedFiles[].path</c>, <c>renamedEpisodeFiles[].path/previousPath</c>,
/// Radarr <c>movie.folderPath</c>, <c>movieFile.path</c>, <c>deletedFiles[].path</c>, <c>renamedMovieFiles[].path/previousPath</c>.
/// <para>
/// Ausgewertet werden <c>Download</c>, <c>Rename</c>, <c>EpisodeFileDelete</c>, <c>MovieFileDelete</c>, <c>SeriesDelete</c>,
/// <c>MovieDelete</c>; alles andere (auch <c>Test</c>) bestätigt der Endpunkt ohne Wirkung. Dateipfade werden auf ihren Ordner
/// gekürzt (Teil-Scan-Ordner, Review T-1), alle Pfade laufen über <see cref="IPathMapper"/>, nur Ordner unter einem Ordner einer
/// Bibliothek der Instanz zählen.
/// </para>
/// </summary>
public sealed partial class ArrWebhookReceiver(
    ArrInstanceService instances,
    IPathMapper mapper,
    ArrScanDebouncer debouncer,
    ILogger<ArrWebhookReceiver> logger)
{
    private static readonly HashSet<string> Handled = new(StringComparer.OrdinalIgnoreCase)
    {
        "Download", "Rename", "EpisodeFileDelete", "MovieFileDelete", "SeriesDelete", "MovieDelete",
    };

    private static readonly HashSet<string> WholeFolder = new(StringComparer.OrdinalIgnoreCase) { "SeriesDelete", "MovieDelete" };

    public async Task<ArrWebhookOutcome> HandleAsync(Guid instanceId, JsonElement payload, CancellationToken cancellationToken)
    {
        var eventType = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("eventType", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString() ?? string.Empty
            : string.Empty;
        if (!Handled.Contains(eventType))
            return new ArrWebhookOutcome(eventType, 0, 0);

        var target = await instances.LoadTargetAsync(instanceId, cancellationToken).ConfigureAwait(false);
        if (target is null)
            return new ArrWebhookOutcome(eventType, 0, 0);

        var folders = new HashSet<string>(StringComparer.Ordinal);
        var ignored = 0;
        foreach (var (foreign, isFile) in ForeignPaths(payload, eventType))
        {
            var local = mapper.ToLocal(foreign, target.Mappings);
            if (local is not null && isFile)
                local = ArrPaths.Parent(local);
            var library = local is null ? null : target.LibraryFolders.FirstOrDefault(f => ArrPaths.IsUnder(local, f.Path));
            if (library is null)
            {
                ignored++;
                LogIgnored(logger, instanceId, eventType);
                continue;
            }
            if (folders.Add(local!))
                debouncer.Add(library.LibraryId, local!);
        }
        return new ArrWebhookOutcome(eventType, folders.Count, ignored);
    }

    /// <summary>Fremde Pfade aus dem Payload: Dateien (werden auf den Ordner gekürzt) und, wenn keine Datei genannt ist, der Ordner der Serie bzw. des Films.</summary>
    public static IEnumerable<(string Path, bool IsFile)> ForeignPaths(JsonElement payload, string eventType)
    {
        var files = new List<string>();
        if (!WholeFolder.Contains(eventType))
        {
            AddPath(files, payload, "episodeFile", "path");
            AddPath(files, payload, "movieFile", "path");
            foreach (var list in new[] { "deletedFiles", "renamedEpisodeFiles", "renamedMovieFiles" })
            {
                if (payload.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        AddString(files, item, "path");
                        AddString(files, item, "previousPath");
                    }
                }
            }
        }
        if (files.Count > 0)
            return files.Distinct(StringComparer.Ordinal).Select(f => (f, true));

        var folders = new List<string>();
        AddPath(folders, payload, "series", "path");
        AddPath(folders, payload, "movie", "folderPath");
        return folders.Select(f => (f, false));
    }

    private static void AddPath(List<string> target, JsonElement payload, string objectName, string property)
    {
        if (payload.TryGetProperty(objectName, out var element) && element.ValueKind == JsonValueKind.Object)
            AddString(target, element, property);
    }

    private static void AddString(List<string> target, JsonElement element, string property)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text)
            target.Add(text);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Webhook of *arr instance {InstanceId} ({EventType}): path outside all library folders ignored")]
    private static partial void LogIgnored(ILogger logger, Guid instanceId, string eventType);
}
