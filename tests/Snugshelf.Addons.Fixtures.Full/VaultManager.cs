using System.Text.Json;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// The media manager <c>vault</c> (contract 1.5.0, plan decision 16) for both content kinds. A service's settings are
/// <c>{ "roots": [local folders], "removeEntry": bool }</c>; it covers a library when a root lies under or above one of the
/// library's folders, and owns a file of <see cref="ServiceState.VaultFiles"/> when a root contains its path (two
/// services: ambiguous). Deleting removes the file from disk and from the list, the action <see cref="ForgetAction"/>
/// (audit detail <see cref="ForgetDetailName"/>) clears the entry's monitored flags, an entry is removed after the delete
/// only with <c>removeEntry</c>, and a webhook body <c>{ "folders": [...] }</c> reports changed folders.
/// </summary>
public sealed class VaultManager(IAddonStore store, ServiceModes modes, TimeProvider time, IMediaManagerEvents events) : IMediaManager
{
    public const string Kind = "vault";
    public const string ForgetAction = "forget";
    public const string ForgetDetailName = "Entry";
    public const string PathUnverifiedCode = "path_unverified";
    public const string ActionUnknownCode = "action_unknown";

    /// <summary>Counter (<c>count:</c>) and last body (<c>last:</c>, the folders) of the webhook calls.</summary>
    public const string WebhookCounter = "vault-webhook";

    public const string OwnershipChangeMember = "vault.ownership-change";
    public const string CoverageMember = "vault.coverage";
    public const string SnapshotMember = "vault.snapshot";
    public const string ResolveMember = "vault.resolve";
    public const string MonitoredMember = "vault.monitored";
    public const string MonitoredRefsMember = "vault.monitored-refs";
    public const string EntryFilesMember = "vault.entry-files";
    public const string DeleteMember = "vault.delete";
    public const string ActionMember = "vault.action";
    public const string RemoveEntryMember = "vault.remove-entry";
    public const string DateAddedMember = "vault.date-added";
    public const string WebhookMember = "vault.webhook";

    /// <summary>The library id a <see cref="ServiceModes.BadKey"/> coverage names, which the host never asked for.</summary>
    public static readonly Guid UnaskedLibrary = new("0badc0de-0000-4000-8000-000000000001");

    public IReadOnlyList<string> ContentKinds { get; } = [ServiceRules.Movie, ServiceRules.Series];

    public IReadOnlyList<ManagerActionKind> ActionKinds { get; } = [new(ForgetAction, ForgetDetailName)];

    public bool IsOwnershipChange(string oldSettingsJson, string newSettingsJson)
    {
        modes.Behave(OwnershipChangeMember);
        try
        {
            return !JsonNode.DeepEquals(Parse(oldSettingsJson), Parse(newSettingsJson));
        }
        catch (JsonException)
        {
            return !string.Equals(oldSettingsJson, newSettingsJson, StringComparison.Ordinal);
        }
    }

    public async Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraries);
        if (await modes.BehaveAsync(CoverageMember, time, cancellationToken))
            return [new ManagerCoverage(UnaskedLibrary, [], true)];
        return [.. libraries.Select(library => new ManagerCoverage(
            library.Id,
            [.. services.Where(s => VaultSettings.Of(s).Roots.Any(root =>
                library.Folders.Any(folder => ServiceState.IsUnder(root, folder) || ServiceState.IsUnder(folder, root)))).Select(s => s.Id)],
            true))];
    }

    public async Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (await modes.BehaveAsync(SnapshotMember, time, cancellationToken))
            return null!;
        var files = await ServiceState.ReadListAsync<VaultFile>(store, ServiceState.VaultFiles, cancellationToken);
        return new VaultSnapshot([.. services.Select(s => (s.Id, VaultSettings.Of(s).Roots))], files, modes, time);
    }

    public async Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(scope);
        var badKey = await modes.BehaveAsync(EntryFilesMember, time, cancellationToken);
        var entryFiles = Owned(service, await ServiceState.ReadListAsync<VaultFile>(store, ServiceState.VaultFiles, cancellationToken))
            .Where(f => f.EntryKey == entryKey).ToList();
        if (entryFiles.Count == 0)
            return ManagerCallResult<ManagerEntryFiles>.EntryNotFound();
        var inScope = scope.Level switch
        {
            ManagerScopeLevels.Season => entryFiles.Where(f => f.Season == scope.SeasonNumber),
            ManagerScopeLevels.Episode => entryFiles.Where(f => f.Season == scope.SeasonNumber && f.Episode == scope.EpisodeNumber),
            _ => entryFiles,
        };
        IReadOnlyList<ManagerFile> files = [.. inScope.Select(f => new ManagerFile(
            badKey ? ServiceModes.InvalidKey : f.FileKey, f.LocalPath, f.Size ?? SizeOnDisk(f.LocalPath), f.Season))];
        var payload = new JsonObject { ["entryKey"] = entryKey }.ToJsonString();
        return ManagerCallResult<ManagerEntryFiles>.Ok(new ManagerEntryFiles(files, new ManagerPendingAction(ForgetAction, payload)));
    }

    public async Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (await modes.BehaveAsync(DeleteMember, time, cancellationToken))
            return null!;
        var roots = VaultSettings.Of(service).Roots;
        var removed = await ServiceState.UpdateListAsync<VaultFile, VaultFile?>(store, ServiceState.VaultFiles, files =>
        {
            var file = files.FirstOrDefault(f => f.EntryKey == entryKey && f.FileKey == fileKey);
            if (file is null || !roots.Any(root => ServiceState.IsUnder(file.LocalPath, root)))
                return null;
            files.Remove(file);
            return file;
        }, cancellationToken);
        if (removed is null)
            return ManagerCallResult<bool>.EntryNotFound();
        if (File.Exists(removed.LocalPath))
            File.Delete(removed.LocalPath);
        return ManagerCallResult<bool>.Ok(true);
    }

    public async Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (await modes.BehaveAsync(ActionMember, time, cancellationToken))
            return null!;
        if (actionKind != ForgetAction)
            return ManagerCallResult<bool>.Unavailable(ActionUnknownCode);
        var entryKey = JsonNode.Parse(payloadJson)?["entryKey"]?.GetValue<string>();
        var roots = VaultSettings.Of(service).Roots;
        var changed = await ServiceState.UpdateListAsync<VaultFile, int>(store, ServiceState.VaultFiles, files =>
        {
            var count = 0;
            for (var i = 0; i < files.Count; i++)
            {
                if (files[i].EntryKey != entryKey || !roots.Any(root => ServiceState.IsUnder(files[i].LocalPath, root)))
                    continue;
                files[i] = files[i] with { Monitored = false };
                count++;
            }
            return count;
        }, cancellationToken);
        return changed == 0 ? ManagerCallResult<bool>.EntryNotFound() : ManagerCallResult<bool>.Ok(true);
    }

    public async Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (await modes.BehaveAsync(RemoveEntryMember, time, cancellationToken))
            return ManagerCallResult<ManagerEntryRemoval>.Ok((ManagerEntryRemoval)99);
        if (!VaultSettings.Of(service).RemoveEntry
            || Owned(service, await ServiceState.ReadListAsync<VaultFile>(store, ServiceState.VaultFiles, cancellationToken)).Any(f => f.EntryKey == entryKey))
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        await ServiceState.UpdateListAsync<string, bool>(store, ServiceState.VaultRemoved, removed =>
        {
            removed.Add(entryKey);
            return true;
        }, cancellationToken);
        return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Removed);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetDateAddedAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(folders);
        if (await modes.BehaveAsync(DateAddedMember, time, cancellationToken))
            return new Dictionary<string, DateTimeOffset> { [""] = time.GetUtcNow() };
        var roots = services.SelectMany(s => VaultSettings.Of(s).Roots).ToList();
        var dates = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        foreach (var file in await ServiceState.ReadListAsync<VaultFile>(store, ServiceState.VaultFiles, cancellationToken))
        {
            if (file.DateAdded is not { } added
                || !folders.Any(folder => ServiceState.IsUnder(file.LocalPath, folder))
                || !roots.Any(root => ServiceState.IsUnder(file.LocalPath, root)))
                continue;
            dates[file.LocalPath] = dates.TryGetValue(file.LocalPath, out var known) && known < added ? known : added;
        }
        return dates;
    }

    public async Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(webhook);
        await modes.BehaveAsync(WebhookMember, time, cancellationToken);
        var body = JsonNode.Parse(webhook.Body.Span) as JsonObject;
        List<string> folders = body?["folders"] is JsonArray array
            ? [.. array.Select(n => n?.GetValue<string>()).OfType<string>()]
            : [];
        await FixtureState.IncrementAsync(store, WebhookCounter, cancellationToken);
        await FixtureState.SetLastAsync(store, WebhookCounter, folders, cancellationToken);
        if (folders.Count > 0)
            events.FoldersChanged(service.Id, folders);
    }

    private static IEnumerable<VaultFile> Owned(ServiceRecord service, IEnumerable<VaultFile> files)
    {
        var roots = VaultSettings.Of(service).Roots;
        return files.Where(f => roots.Any(root => ServiceState.IsUnder(f.LocalPath, root)));
    }

    private static long SizeOnDisk(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private static JsonNode? Parse(string? json) => string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json);
}

/// <summary>The settings of a vault service; unreadable settings count as no roots.</summary>
public sealed record VaultSettings(IReadOnlyList<string> Roots, bool RemoveEntry)
{
    public static VaultSettings Of(ServiceRecord service)
    {
        ArgumentNullException.ThrowIfNull(service);
        try
        {
            if (JsonNode.Parse(service.SettingsJson) is JsonObject settings)
            {
                IReadOnlyList<string> roots = settings["roots"] is JsonArray array
                    ? [.. array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>()]
                    : [];
                var removeEntry = settings["removeEntry"] is JsonValue flag && flag.TryGetValue<bool>(out var remove) && remove;
                return new VaultSettings(roots, removeEntry);
            }
        }
        catch (JsonException)
        {
        }
        return new VaultSettings([], false);
    }
}

/// <summary>A vault snapshot: the services' roots and the file list at load; it uses no scoped service afterwards.</summary>
internal sealed class VaultSnapshot(
    IReadOnlyList<(Guid Id, IReadOnlyList<string> Roots)> services,
    IReadOnlyList<VaultFile> files,
    ServiceModes modes,
    TimeProvider time) : IOwnershipSnapshot
{
    public bool Complete => true;

    public IReadOnlyList<ManagerServiceState> Services { get; } = [.. services.Select(s => new ManagerServiceState(s.Id, true))];

    public async Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var badKey = await modes.BehaveAsync(VaultManager.ResolveMember, time, cancellationToken);
        return [.. queries.Select(query =>
        {
            var owners = files.Where(f => f.LocalPath == query.LocalPath)
                .SelectMany(f => services.Where(s => Covers(s.Roots, f.LocalPath)).Select(s => (Service: s.Id, File: f)))
                .ToList();
            return owners.Count switch
            {
                0 => OwnershipResult.None,
                1 => badKey
                    ? OwnershipResult.Owned(owners[0].Service, ServiceModes.InvalidKey, ServiceModes.InvalidKey)
                    : OwnershipResult.Owned(owners[0].Service, owners[0].File.EntryKey, owners[0].File.FileKey),
                _ => OwnershipResult.Ambiguous,
            };
        })];
    }

    public bool? IsMonitored(Guid serviceId, string entryKey)
    {
        modes.Behave(VaultManager.MonitoredMember);
        var entryFiles = EntryFiles(serviceId, entryKey).ToList();
        return entryFiles.Count == 0 ? null : entryFiles.Any(f => f.Monitored);
    }

    public async Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(references);
        await modes.BehaveAsync(VaultManager.MonitoredRefsMember, time, cancellationToken);
        IReadOnlyList<ManagerMonitorState> states = [.. references.Select(reference =>
        {
            var matching = EntryFiles(serviceId, reference.EntryKey)
                .Where(f => (f.Season is null || f.Season == reference.SeasonNumber)
                    && (reference.EpisodeNumber is null || f.Episode is null || f.Episode == reference.EpisodeNumber))
                .ToList();
            return new ManagerMonitorState(reference, matching.Count == 0 ? null : matching.Any(f => f.Monitored));
        })];
        return ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Ok(states);
    }

    private IEnumerable<VaultFile> EntryFiles(Guid serviceId, string entryKey)
    {
        var roots = services.Where(s => s.Id == serviceId).SelectMany(s => s.Roots).ToList();
        return files.Where(f => f.EntryKey == entryKey && Covers(roots, f.LocalPath));
    }

    private static bool Covers(IReadOnlyList<string> roots, string path) => roots.Any(root => ServiceState.IsUnder(path, root));
}
