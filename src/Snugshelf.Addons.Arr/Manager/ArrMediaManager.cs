using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The media manager of one *arr kind (D20, D145, D170): Radarr serves <c>movie</c>, Sonarr <c>series</c>, on the services the
/// host passes. Every member ends its own calls shortly before the host's limit (<see cref="ArrBudget"/>). Every unmonitor kind is
/// declared for both kinds, so a stored duty always finds its action.
/// </summary>
internal abstract class ArrMediaManager(ArrKind kind, ArrServiceOpener opener, ArrApi api, ArrBudget budget, ArrOwnershipService ownership, ArrDateAdded dates)
    : IMediaManager
{
    private readonly string _content = ArrKinds.ContentOf(kind);

    public static IReadOnlyList<ManagerActionKind> UnmonitorActionKinds { get; } =
        [.. ArrActionKinds.All.Select(action => new ManagerActionKind(action, ArrActionKinds.DetailName(action)))];

    public IReadOnlyList<string> ContentKinds { get; } = [ArrKinds.ContentOf(kind)];

    public IReadOnlyList<ManagerActionKind> ActionKinds => UnmonitorActionKinds;

    /// <summary>Path mappings and <c>RemoveEntryAfterDelete</c> compared as parsed values.</summary>
    public bool IsOwnershipChange(string oldSettingsJson, string newSettingsJson) =>
        !ArrSettingsJson.ValueEquals<ArrServiceSettings>(oldSettingsJson, newSettingsJson);

    public async Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken)
    {
        EnsureServed(contentKind);
        return await ownership.GetCoverageAsync(services, libraries, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken)
    {
        EnsureServed(contentKind);
        return await ownership.LoadAsync(services, kind, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken)
    {
        if (!ArrKeys.TryParse(entryKey, out var entry) || ArrMediaManagerEntries.UnmonitorKindOf(kind, scope) is not { } unmonitor)
            return ManagerCallResult<ManagerEntryFiles>.EntryNotFound(ArrErrors.EntryNotFound);
        return await WithCallsAsync(service, calls => ArrMediaManagerEntries.FilesAsync(calls, entry, scope, unmonitor), cancellationToken).ConfigureAwait(false);
    }

    public async Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken)
    {
        if (!ArrKeys.TryParse(fileKey, out var fileId))
            return ManagerCallResult<bool>.EntryNotFound(ArrErrors.EntryNotFound);
        var result = await WithCallsAsync(service, calls => kind == ArrKind.Radarr ? calls.DeleteMovieFileAsync(fileId) : calls.DeleteEpisodeFileAsync(fileId),
            cancellationToken).ConfigureAwait(false);
        return ArrMediaManagerEntries.ToManager(result);
    }

    public async Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken) =>
        ArrMediaManagerEntries.UnmonitorOf(actionKind, payloadJson) is { } unmonitor
            ? await WithCallsAsync(service, calls => ArrMediaManagerEntries.UnmonitorAsync(calls, unmonitor), cancellationToken).ConfigureAwait(false)
            : ManagerCallResult<bool>.Unavailable(ArrMediaManagerEntries.Mismatch);

    /// <summary>Only with <c>RemoveEntryAfterDelete</c> of the service.</summary>
    public async Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey,
        CancellationToken cancellationToken)
    {
        if (!ArrConnections.SettingsOf(service).RemoveEntryAfterDelete)
            return ManagerCallResult<ManagerEntryRemoval>.Ok(ManagerEntryRemoval.Kept);
        if (!ArrKeys.TryParse(entryKey, out var entry))
            return ManagerCallResult<ManagerEntryRemoval>.EntryNotFound(ArrErrors.EntryNotFound);
        return await WithCallsAsync(service, calls => ArrMediaManagerEntries.RemoveEntryAsync(calls, kind, entry), cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetDateAddedAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        EnsureServed(contentKind);
        return await dates.GetByPathAsync(services, folders, cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> WithCallsAsync<T>(ServiceRecord service, Func<ArrServiceCalls, Task<T>> work, CancellationToken cancellationToken)
    {
        using var scope = budget.Start(ArrCallKind.Work, cancellationToken);
        var opened = await opener.OpenAsync(service, scope, cancellationToken).ConfigureAwait(false);
        return await work(new ArrServiceCalls(api, opened, scope)).ConfigureAwait(false);
    }

    private void EnsureServed(string contentKind)
    {
        if (contentKind != _content)
            throw new ArgumentOutOfRangeException(nameof(contentKind), contentKind, $"The {ArrKinds.ToKey(kind)} media manager serves only {_content}.");
    }
}

internal sealed class SonarrMediaManager(ArrServiceOpener opener, ArrApi api, ArrBudget budget, ArrOwnershipService ownership, ArrDateAdded dates)
    : ArrMediaManager(ArrKind.Sonarr, opener, api, budget, ownership, dates);

internal sealed class RadarrMediaManager(ArrServiceOpener opener, ArrApi api, ArrBudget budget, ArrOwnershipService ownership, ArrDateAdded dates)
    : ArrMediaManager(ArrKind.Radarr, opener, api, budget, ownership, dates);
