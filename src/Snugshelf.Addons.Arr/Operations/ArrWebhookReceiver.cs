using System.Text.Json;
using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// Reads the payload of the webhook connection of Sonarr and Radarr. Fields checked against
/// <c>src/NzbDrone.Core/Notifications/Webhook/</c> of both projects (branch <c>develop</c>, 2026-11-20): <c>eventType</c> as text,
/// Sonarr <c>series.path</c>, <c>episodeFile.path</c>, <c>deletedFiles[].path</c>, <c>renamedEpisodeFiles[].path/previousPath</c>, Radarr
/// <c>movie.folderPath</c>, <c>movieFile.path</c>, <c>deletedFiles[].path</c>, <c>renamedMovieFiles[].path/previousPath</c>.
/// <para>
/// Any event outside the sets below, <c>Test</c> included, is confirmed without effect. A file counts as its folder; a folder counts
/// when it lies under a folder of any library of the instance's kind (D145).
/// </para>
/// </summary>
internal sealed partial class ArrWebhookReceiver(
    IAddonServices services, IRequestBackendEvents requests, IMediaManagerEvents files, ILogger<ArrWebhookReceiver> logger)
{
    private static readonly HashSet<string> ScanEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "Download", "Rename", "EpisodeFileDelete", "MovieFileDelete", "SeriesDelete", "MovieDelete",
    };

    /// <summary>Events that start the request sync early (D146): a grab starts a download, a download import ends one.</summary>
    private static readonly HashSet<string> QueueEvents = new(StringComparer.OrdinalIgnoreCase) { "Grab", "Download" };

    /// <summary>
    /// Events that change what an instance holds (D148): added, imported, deleted (<c>WebhookEventType</c> of both, develop Radarr
    /// 68dd818a7a, Sonarr 5c6c271fda).
    /// </summary>
    private static readonly HashSet<string> HoldingsEvents = new(StringComparer.OrdinalIgnoreCase)
    {
        "MovieAdded", "SeriesAdd", "Download", "MovieDelete", "SeriesDelete", "MovieFileDelete", "EpisodeFileDelete",
    };

    private static readonly HashSet<string> WholeFolderEvents = new(StringComparer.OrdinalIgnoreCase) { "SeriesDelete", "MovieDelete" };

    public async Task<AddonResult> HandleAsync(Guid instanceId, JsonElement payload, CancellationToken cancellationToken) =>
        AddonResult.Json(await ReceiveAsync(instanceId, payload, cancellationToken).ConfigureAwait(false));

    private async Task<ArrWebhookOutcome> ReceiveAsync(Guid instanceId, JsonElement payload, CancellationToken cancellationToken)
    {
        var eventType = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("eventType", out var type) && type.ValueKind == JsonValueKind.String
            ? type.GetString()!
            : string.Empty;
        var nothing = new ArrWebhookOutcome(eventType, 0, 0);
        if (!ScanEvents.Contains(eventType) && !QueueEvents.Contains(eventType) && !HoldingsEvents.Contains(eventType))
            return nothing;
        if (await services.FindInstanceAsync(instanceId, cancellationToken).ConfigureAwait(false) is not { } instance)
            return nothing;
        if (QueueEvents.Contains(eventType))
            requests.QueueChanged(instanceId);
        if (HoldingsEvents.Contains(eventType))
            requests.HoldingsChanged(instanceId);
        if (!ScanEvents.Contains(eventType))
            return nothing;

        var mappings = ArrConnections.SettingsOf(instance).PathMappings;
        var libraries = await services.ListKindLibrariesAsync(cancellationToken).ConfigureAwait(false);
        var libraryFolders = ArrLibraryFolders.FoldersOf(libraries, ArrKinds.Parse(instance.Kind));
        var folders = new HashSet<string>(StringComparer.Ordinal);
        var ignored = 0;
        foreach (var (foreign, isFile) in ForeignPaths(payload, eventType))
        {
            var local = ArrPathMapper.ToLocal(foreign, mappings);
            if (local is not null && isFile)
                local = LocalPaths.Parent(local);
            if (local is null || !ArrLibraryFolders.IsUnderAny(local, libraryFolders))
            {
                ignored++;
                LogIgnored(logger, instanceId, eventType);
                continue;
            }
            folders.Add(local);
        }
        if (folders.Count > 0)
            files.FoldersChanged(instanceId, [.. folders.Order(StringComparer.Ordinal)]);
        return new ArrWebhookOutcome(eventType, folders.Count, ignored);
    }

    /// <summary>The paths of the payload as *arr sees them: its files or, when it names none, the folder of the series or movie.</summary>
    public static IEnumerable<(string Path, bool IsFile)> ForeignPaths(JsonElement payload, string eventType)
    {
        var named = new List<string>();
        if (!WholeFolderEvents.Contains(eventType))
        {
            AddPath(named, payload, "episodeFile", "path");
            AddPath(named, payload, "movieFile", "path");
            foreach (var list in new[] { "deletedFiles", "renamedEpisodeFiles", "renamedMovieFiles" })
            {
                if (payload.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        AddString(named, item, "path");
                        AddString(named, item, "previousPath");
                    }
                }
            }
        }
        if (named.Count > 0)
            return named.Distinct(StringComparer.Ordinal).Select(f => (f, true));

        AddPath(named, payload, "series", "path");
        AddPath(named, payload, "movie", "folderPath");
        return named.Select(f => (f, false));
    }

    private static void AddPath(List<string> target, JsonElement payload, string objectName, string property)
    {
        if (payload.TryGetProperty(objectName, out var element))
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
