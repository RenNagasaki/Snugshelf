using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Paths;
using Snugshelf.Data;
using Snugshelf.Integrations.Managers;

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
/// gekürzt (Teil-Scan-Ordner, Review T-1), alle Pfade laufen über <see cref="IPathMapper"/>. Since D145 a folder counts when it
/// lies under a folder of any library of the instance's kind (kind from the library type handler, never clips, never a
/// library with <c>DeletingAt</c>); there is no library link any more.
/// </para>
/// <para>
/// <c>Grab</c> and <c>Download</c> of a known instance report a queue change (request sync, D146); <c>Grab</c> scans nothing.
/// <c>MovieAdded</c>, <c>SeriesAdd</c>, <c>Download</c>, <c>MovieDelete</c>, <c>SeriesDelete</c>, <c>MovieFileDelete</c> and
/// <c>EpisodeFileDelete</c> of a known instance report a holdings change (library sync, D148; <c>WebhookEventType</c> of
/// both, develop Radarr 68dd818a7a, Sonarr 5c6c271fda).
/// </para>
/// <para>
/// Everything goes through the host events of <see cref="ArrAddon.AddonId"/> (<see cref="IServiceEventsFactory"/>,
/// decision 9): folder changes to the generic partial scan debouncer, queue and holdings changes to the syncs.
/// </para>
/// </summary>
public sealed partial class ArrWebhookReceiver(
    IDbContextFactory<SnugshelfDbContext> contexts,
    ArrInstanceConnections connections,
    ArrLibraryFolders libraries,
    IPathMapper mapper,
    IServiceEventsFactory events,
    ILogger<ArrWebhookReceiver> logger)
{
    private static readonly HashSet<string> Handled = new(StringComparer.OrdinalIgnoreCase)
    {
        "Download", "Rename", "EpisodeFileDelete", "MovieFileDelete", "SeriesDelete", "MovieDelete",
    };

    /// <summary>Events that start the request sync early (D146): a grab starts a download, a download import ends one.</summary>
    private static readonly HashSet<string> RequestEvents = new(StringComparer.OrdinalIgnoreCase) { "Grab", "Download" };

    /// <summary>Events that change what an instance holds (D148): added, imported, deleted.</summary>
    private static readonly HashSet<string> LibraryEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "MovieAdded", "SeriesAdd", "Download", "MovieDelete", "SeriesDelete", "MovieFileDelete", "EpisodeFileDelete",
    };

    private static readonly HashSet<string> WholeFolder = new(StringComparer.OrdinalIgnoreCase) { "SeriesDelete", "MovieDelete" };

    private readonly AddonServiceEvents _events = events.For(ArrAddon.AddonId);

    public async Task<ArrWebhookOutcome> HandleAsync(Guid instanceId, JsonElement payload, CancellationToken cancellationToken)
    {
        var eventType = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("eventType", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString() ?? string.Empty
            : string.Empty;
        if (!Handled.Contains(eventType) && !RequestEvents.Contains(eventType) && !LibraryEvents.Contains(eventType))
            return new ArrWebhookOutcome(eventType, 0, 0);

        IReadOnlyList<PathMapping> mappings;
        List<string> libraryFolders;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var instance = await ArrServices.Of(db.ExternalServices.AsNoTracking()).SingleOrDefaultAsync(i => i.Id == instanceId, cancellationToken)
                .ConfigureAwait(false);
            if (instance is null)
                return new ArrWebhookOutcome(eventType, 0, 0);
            if (RequestEvents.Contains(eventType))
                _events.RequestBackend.QueueChanged(instanceId);
            if (LibraryEvents.Contains(eventType))
                _events.RequestBackend.HoldingsChanged(instanceId);
            if (!Handled.Contains(eventType))
                return new ArrWebhookOutcome(eventType, 0, 0);
            var connected = connections.Connect(instance);
            mappings = connected.Mappings;
            var all = await libraries.LoadAsync(db, cancellationToken).ConfigureAwait(false);
            libraryFolders = [.. ArrLibraryFolders.FoldersOf(all, connected.Kind)];
        }

        var folders = new HashSet<string>(StringComparer.Ordinal);
        var ignored = 0;
        foreach (var (foreign, isFile) in ForeignPaths(payload, eventType))
        {
            var local = mapper.ToLocal(foreign, mappings);
            if (local is not null && isFile)
                local = LocalPaths.Parent(local);
            if (local is null || !libraryFolders.Any(f => LocalPaths.IsUnder(local, f)))
            {
                ignored++;
                LogIgnored(logger, instanceId, eventType);
                continue;
            }
            folders.Add(local);
        }
        if (folders.Count > 0)
            _events.MediaManager.FoldersChanged(instanceId, [.. folders.Order(StringComparer.Ordinal)]);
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
