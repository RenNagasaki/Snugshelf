using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// An addon's media manager through <see cref="AddonServiceCalls"/> (decision 6): static members as read at load, every
/// call guarded with its time limit (<see cref="SnapshotTimeout"/> for the coverage, a snapshot load and the snapshot's
/// I/O, <see cref="CallTimeout"/> for files, a delete, an action, an entry removal and a webhook,
/// <see cref="RequestTimeout"/> otherwise) and its value check. A failure answers as the service not answering
/// (<see cref="ManagerCallStatus.Unavailable"/>, an incomplete snapshot or coverage, <c>Unknown</c> ownership).
/// </summary>
internal sealed class GuardedMediaManager(
    LoadedAddon addon,
    string kind,
    Type managerType,
    IReadOnlyList<string> contentKinds,
    IReadOnlyList<ManagerActionKind> actionKinds,
    AddonServiceCalls calls) : IMediaManager
{
    public static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private const string Failed = AddonErrors.HandlerFailed;

    private readonly HashSet<string> _actionKinds = actionKinds.Select(a => a.Kind).ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<string> ContentKinds => contentKinds;

    public IReadOnlyList<ManagerActionKind> ActionKinds => actionKinds;

    /// <summary>A failing check counts as an ownership change, the conservative answer (rules move to DryRun).</summary>
    public bool IsOwnershipChange(string oldSettingsJson, string newSettingsJson) =>
        calls.Run<IMediaManager, bool>(addon, managerType, What("IsOwnershipChange"), m => m.IsOwnershipChange(oldSettingsJson, newSettingsJson), _ => null, true);

    public Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken)
    {
        var serviceIds = services.Select(s => s.Id).ToHashSet();
        var libraryIds = libraries.Select(l => l.Id).ToHashSet();
        return Call(What("coverage"), SnapshotTimeout, (m, ct) => m.GetCoverageAsync(services, contentKind, libraries, ct),
            coverage => Coverage(coverage, libraryIds, serviceIds),
            () => [.. libraries.Select(l => new ManagerCoverage(l.Id, [], false))], cancellationToken);
    }

    public async Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken)
    {
        var unanswered = new UnansweredSnapshot([.. services.Select(s => new ManagerServiceState(s.Id, false, Failed))]);
        var snapshot = await Call(What("snapshot"), SnapshotTimeout, (m, ct) => m.LoadSnapshotAsync(services, contentKind, ct),
            s => s is null ? "no snapshot." : null, () => unanswered, cancellationToken).ConfigureAwait(false);
        if (ReferenceEquals(snapshot, unanswered))
            return unanswered;
        var states = calls.Run(addon.Id, What("snapshot services"), () => snapshot.Services,
            s => s is null || s.Any(state => state is null) ? "no service states." : null, unanswered.Services);
        return ReferenceEquals(states, unanswered.Services)
            ? unanswered
            : new GuardedOwnershipSnapshot(addon.Id, What("snapshot"), snapshot, [.. states], calls);
    }

    public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken) =>
        Call(What("entry files"), CallTimeout, (m, ct) => m.GetEntryFilesAsync(service, entryKey, scope, ct), EntryFiles,
            () => ManagerCallResult<ManagerEntryFiles>.Unavailable(Failed), cancellationToken);

    public Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken) =>
        Call(What("file delete"), CallTimeout, (m, ct) => m.DeleteFileAsync(service, entryKey, fileKey, ct), NotNull,
            () => ManagerCallResult<bool>.Unavailable(Failed), cancellationToken);

    public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
        Call(What("action " + actionKind), CallTimeout, (m, ct) => m.RunActionAsync(service, actionKind, payloadJson, ct), NotNull,
            () => ManagerCallResult<bool>.Unavailable(Failed), cancellationToken);

    public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken) =>
        Call(What("entry removal"), CallTimeout, (m, ct) => m.RemoveEntryAfterDeleteAsync(service, entryKey, ct),
            r => r is null ? "no result." : r.IsOk && !Enum.IsDefined(r.Value) ? $"the removal {(int)r.Value} is not defined." : null,
            () => ManagerCallResult<ManagerEntryRemoval>.Unavailable(Failed), cancellationToken);

    public Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetDateAddedAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        Call(What("date added"), RequestTimeout, (m, ct) => m.GetDateAddedAsync(services, contentKind, folders, ct),
            dates => dates is not null && dates.Keys.Any(string.IsNullOrEmpty) ? "a date added has no path." : null,
            () => null, cancellationToken);

    public Task HandleWebhookAsync(ServiceRecord service, ServiceWebhook webhook, CancellationToken cancellationToken) =>
        Call(What("webhook"), CallTimeout, async (m, ct) =>
        {
            await m.HandleWebhookAsync(service, webhook, ct).ConfigureAwait(false);
            return true;
        }, _ => null, () => false, cancellationToken);

    private string? EntryFiles(ManagerCallResult<ManagerEntryFiles>? result)
    {
        if (result is null)
            return "no result.";
        if (!result.IsOk)
            return null;
        foreach (var file in result.Value!.Files)
        {
            if (ServiceValueChecks.Key(file.FileKey, "file key") is { } problem)
                return problem;
            if (file.Size < 0)
                return $"the size of file '{file.FileKey}' is negative.";
        }
        if (result.Value.PendingAction is not { } action)
            return null;
        if (!_actionKinds.Contains(action.Kind))
            return $"the action kind '{action.Kind}' is not declared.";
        return action.PayloadJson is null || action.PayloadJson.Length > ExternalPendingAction.MaxPayloadLength
            ? $"the payload of action '{action.Kind}' is missing or longer than {ExternalPendingAction.MaxPayloadLength} characters."
            : null;
    }

    private static string? Coverage(IReadOnlyList<ManagerCoverage>? coverage, HashSet<Guid> libraryIds, HashSet<Guid> serviceIds)
    {
        if (coverage is null)
            return "no coverage.";
        foreach (var entry in coverage)
        {
            if (!libraryIds.Contains(entry.LibraryId))
                return $"the coverage names library {entry.LibraryId}, which was not asked.";
            if (entry.ServiceIds.FirstOrDefault(id => !serviceIds.Contains(id)) is var unknown && unknown != Guid.Empty)
                return $"the coverage names service {unknown}, which was not asked.";
        }
        return null;
    }

    private static string? NotNull<T>(T? value) where T : class => value is null ? "no result." : null;

    private Task<T> Call<T>(string what, TimeSpan timeout, Func<IMediaManager, CancellationToken, Task<T>> call, Func<T, string?> check,
        Func<T> fallback, CancellationToken cancellationToken) =>
        calls.CallAsync(addon, managerType, what, timeout, call, check, fallback, cancellationToken);

    private string What(string member) => $"{member} of media manager '{kind}'";

    /// <summary>The snapshot of a manager that did not answer: incomplete, every service unanswered, everything unknown.</summary>
    internal sealed class UnansweredSnapshot(IReadOnlyList<ManagerServiceState> services) : IOwnershipSnapshot
    {
        public bool Complete => false;

        public IReadOnlyList<ManagerServiceState> Services => services;

        public Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OwnershipResult>>([.. queries.Select(_ => OwnershipResult.Unknown)]);

        public bool? IsMonitored(Guid serviceId, string entryKey) => null;

        public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
            CancellationToken cancellationToken) =>
            Task.FromResult(ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Unavailable(Failed));
    }
}

/// <summary>
/// An addon's ownership snapshot: <see cref="Services"/> read once after the load, <see cref="Complete"/> and
/// <see cref="IsMonitored"/> guarded synchronously, <see cref="ResolveAsync"/> and <see cref="GetMonitoredAsync"/> with
/// the snapshot time limit. A resolution must answer every query, and an owner must be a service of the snapshot with
/// valid keys; otherwise every query is <c>Unknown</c>.
/// </summary>
internal sealed class GuardedOwnershipSnapshot(string addonId, string what, IOwnershipSnapshot inner, IReadOnlyList<ManagerServiceState> services,
    AddonServiceCalls calls) : IOwnershipSnapshot
{
    private readonly HashSet<Guid> _serviceIds = services.Select(s => s.ServiceId).ToHashSet();

    public bool Complete => calls.Run(addonId, what + " Complete", () => inner.Complete, _ => null, false);

    public IReadOnlyList<ManagerServiceState> Services => services;

    public Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken) =>
        calls.CallAsync(addonId, what + " resolve", GuardedMediaManager.SnapshotTimeout, ct => inner.ResolveAsync(queries, ct),
            results => Resolution(results, queries.Count),
            () => [.. queries.Select(_ => OwnershipResult.Unknown)], cancellationToken);

    public bool? IsMonitored(Guid serviceId, string entryKey) =>
        calls.Run(addonId, what + " IsMonitored", () => inner.IsMonitored(serviceId, entryKey), _ => null, (bool?)null);

    public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken) =>
        calls.CallAsync(addonId, what + " monitored", GuardedMediaManager.SnapshotTimeout, ct => inner.GetMonitoredAsync(serviceId, references, ct),
            r => r is null ? "no result." : r.IsOk && r.Value!.Count != references.Count ? $"{r.Value.Count} monitored states for {references.Count} references." : null,
            () => ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Unavailable(AddonErrors.HandlerFailed), cancellationToken);

    private string? Resolution(IReadOnlyList<OwnershipResult>? results, int count)
    {
        if (results is null || results.Count != count)
            return $"{results?.Count ?? 0} results for {count} queries.";
        foreach (var result in results)
        {
            if (result is null)
                return "a result is missing.";
            if (result.Status != OwnershipStatus.Owned)
                continue;
            if (result.ServiceId is not { } serviceId || !_serviceIds.Contains(serviceId))
                return $"an owner names service {result.ServiceId}, which is not in the snapshot.";
            if (ServiceValueChecks.Key(result.EntryKey, "entry key") is { } entry)
                return entry;
            if (result.FileKey is not null && ServiceValueChecks.Key(result.FileKey, "file key") is { } file)
                return file;
        }
        return null;
    }
}
