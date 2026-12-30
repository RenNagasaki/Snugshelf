using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Abstractions.Managers;

/// <summary>
/// A media manager (contract 1.5.0, ADDONS.md 1.1): owns library files by path, deletes them file by file, runs its own
/// follow-up actions (unmonitor) and answers the deletion rule condition "monitored" (D12, D20, D145). Registered with
/// <c>IAddonBuilder.AddMediaManager</c> under a kind (<see cref="ServiceRules.KindPattern"/>), listed in the manifest's
/// <c>contributes.mediaManagers</c>, label <c>mediaManagers.&lt;kind&gt;</c> in <c>en</c>; Sonarr and Radarr come from
/// the first-party addon <c>snugshelf.arr</c>. A service row of the addon and kind with the point <see cref="ServiceRules.MediaManager"/> is
/// one of its services. Deletion stays file level after the host's path and size comparison, never a fallback to direct
/// deletion.
/// <para>The host reads <see cref="ContentKinds"/> and <see cref="ActionKinds"/> once at load. Calls run outside core
/// transactions in a scope per call with a time limit (2 min for a snapshot load,
/// <see cref="IOwnershipSnapshot.ResolveAsync"/>, <see cref="IOwnershipSnapshot.GetMonitoredAsync"/>, a file list, a delete,
/// an action and an entry removal; 15 min for the added dates; 15 s for the coverage; 10 s for a webhook). A manager ends
/// its own calls shortly before the limit, so a slow service is an outage. An outage of a service is a result
/// (<see cref="ManagerCallResult{T}.Unavailable"/>, a service state that did not answer), never an exception. An exception,
/// the time limit or an invalid returned value (a key outside <see cref="ServiceRules.KeyPattern"/>, an undeclared action
/// kind, a payload over 20000 characters) counts as the service not answering and raises <c>addon.handler_failed</c>.</para>
/// </summary>
public interface IMediaManager
{
    /// <summary>The content kinds this manager serves (<see cref="ServiceRules.Movie"/>, <see cref="ServiceRules.Series"/>), at least one.</summary>
    IReadOnlyList<string> ContentKinds { get; }

    /// <summary>The kinds of <see cref="ManagerPendingAction"/> this manager runs, each with its audit detail name.</summary>
    IReadOnlyList<ManagerActionKind> ActionKinds { get; }

    /// <summary>
    /// Whether a settings change of a service changes which files it owns (the host then moves armed manager-dependent rules
    /// to DryRun). Default: the parsed JSON differs (key order ignored; unparsable text compares as text).
    /// </summary>
    bool IsOwnershipChange(string oldSettingsJson, string newSettingsJson) => ServiceSettingsJson.Differ(oldSettingsJson, newSettingsJson);

    /// <summary>Per library: the services whose folders lie under or contain one of its folders; a library is managed when one does.</summary>
    Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken);

    /// <summary>Ownership of <paramref name="contentKind"/> across <paramref name="services"/> at one point in time.</summary>
    Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken);

    /// <summary>The files of an entry in <paramref name="scope"/> and the follow-up action that fits the scope.</summary>
    Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken);

    /// <summary>Deletes one file of an entry through the service; <c>true</c> when it is gone.</summary>
    Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken);

    /// <summary>Runs a follow-up action of a declared <paramref name="actionKind"/> with the payload of <see cref="ManagerPendingAction"/>.</summary>
    Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken);

    /// <summary>After every file of an entry is deleted: removes the entry when the service's settings ask for it.</summary>
    Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey, CancellationToken cancellationToken);

    /// <summary>
    /// The earliest date the services report per local file path under <paramref name="folders"/> (date added of a scan);
    /// <c>null</c> when the manager does not report dates.
    /// </summary>
    Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetDateAddedAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>?>(null);

    /// <summary>A verified webhook call to one of the manager's services; the default ignores it.</summary>
    Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class ServiceSettingsJson
{
    public static bool Differ(string? oldJson, string? newJson)
    {
        try
        {
            return !JsonNode.DeepEquals(Parse(oldJson), Parse(newJson));
        }
        catch (JsonException)
        {
            return !string.Equals(oldJson, newJson, StringComparison.Ordinal);
        }
    }

    private static JsonNode? Parse(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json);
}
