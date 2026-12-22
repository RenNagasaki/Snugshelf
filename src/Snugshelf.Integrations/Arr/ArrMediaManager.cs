using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Integrations.Registries;

namespace Snugshelf.Integrations.Arr;

/// <summary>
/// The built-in media manager of one *arr kind (plan <c>m8-ext-requests-managers</c> decision 8): Radarr serves
/// <c>movie</c>, Sonarr <c>series</c>, over today's *arr code (D20, D145). Coverage and ownership from
/// <see cref="IArrOwnership"/> (keys as decimal text through <see cref="ArrKeys"/>), files, deletes, unmonitor and entry
/// removal through <see cref="IArrClient"/>, dates from <see cref="IArrDateAdded"/>. Every *arr unmonitor kind is
/// declared, so a stored duty runs exactly as before the contract.
/// </summary>
public sealed class ArrMediaManager(ArrKind kind, IArrOwnership ownership, IArrClient arr, IArrDateAdded dates) : IBuiltInMediaManager
{
    public static IReadOnlyList<ManagerActionKind> UnmonitorActionKinds { get; } =
    [
        new(ArrActionKinds.UnmonitorMovie, nameof(ArrUnmonitorKind.Movie)),
        new(ArrActionKinds.UnmonitorEpisode, nameof(ArrUnmonitorKind.Episode)),
        new(ArrActionKinds.UnmonitorSeason, nameof(ArrUnmonitorKind.Season)),
        new(ArrActionKinds.UnmonitorSeries, nameof(ArrUnmonitorKind.Series)),
    ];

    private readonly ContentKind content = ArrKinds.ContentOf(kind);

    public string AddonId => ArrAddon.AddonId;

    public string Kind { get; } = ArrKinds.ToKey(kind);

    public IReadOnlyList<string> ContentKinds { get; } = [ExternalContentKinds.ToKey(ArrKinds.ContentOf(kind))];

    public IReadOnlyList<ManagerActionKind> ActionKinds => UnmonitorActionKinds;

    /// <summary>Path mappings and <c>RemoveEntryAfterDelete</c> compared as parsed values, as the *arr instance service does.</summary>
    public bool IsOwnershipChange(string oldSettingsJson, string newSettingsJson) =>
        !ArrSettingsJson.ValueEquals<ArrServiceSettings>(oldSettingsJson, newSettingsJson);

    public async Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<ManagerLibrary> libraries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraries);
        EnsureServed(contentKind);
        var ids = services.Select(s => s.Id).ToHashSet();
        var coverage = (await ownership.GetLibraryCoverageAsync(cancellationToken).ConfigureAwait(false))
            .Where(c => c.Content == content).ToDictionary(c => c.LibraryId);
        return [.. libraries.Select(library => coverage.TryGetValue(library.Id, out var row)
            ? new ManagerCoverage(library.Id, [.. row.InstanceIds.Where(ids.Contains)], row.Complete)
            : new ManagerCoverage(library.Id, [], true))];
    }

    public async Task<IOwnershipSnapshot> LoadSnapshotAsync(IReadOnlyList<ServiceRecord> services, string contentKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        EnsureServed(contentKind);
        var snapshot = await ownership.LoadAsync(content, cancellationToken).ConfigureAwait(false);
        return new ArrMediaManagerSnapshot(snapshot, arr);
    }

    public Task<ManagerCallResult<ManagerEntryFiles>> GetEntryFilesAsync(ServiceRecord service, string entryKey, ManagerScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(scope);
        return ArrMediaManagerEntries.FilesAsync(arr, kind, service.Id, entryKey, scope, cancellationToken);
    }

    public async Task<ManagerCallResult<bool>> DeleteFileAsync(ServiceRecord service, string entryKey, string fileKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        if (!ArrKeys.TryParse(fileKey, out var fileId))
            return ManagerCallResult<bool>.EntryNotFound(ArrCallCodes.EntryNotFound);
        var result = kind == ArrKind.Radarr
            ? await arr.DeleteMovieFileAsync(service.Id, fileId, cancellationToken).ConfigureAwait(false)
            : await arr.DeleteEpisodeFileAsync(service.Id, fileId, cancellationToken).ConfigureAwait(false);
        return ArrMediaManagerEntries.ToManager(result);
    }

    public Task<ManagerCallResult<bool>> RunActionAsync(ServiceRecord service, string actionKind, string payloadJson, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return ArrMediaManagerEntries.UnmonitorAsync(arr, service.Id, actionKind, payloadJson, cancellationToken);
    }

    public Task<ManagerCallResult<ManagerEntryRemoval>> RemoveEntryAfterDeleteAsync(ServiceRecord service, string entryKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(service);
        return ArrMediaManagerEntries.RemoveEntryAsync(arr, kind, service, entryKey, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>?> GetDateAddedAsync(IReadOnlyList<ServiceRecord> services, string contentKind,
        IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(folders);
        EnsureServed(contentKind);
        return await dates.GetByPathAsync(content, folders, cancellationToken).ConfigureAwait(false);
    }

    private void EnsureServed(string contentKind)
    {
        if (!ExternalContentKinds.TryParse(contentKind, out var asked) || asked != content)
            throw new ArgumentOutOfRangeException(nameof(contentKind), contentKind, $"The {Kind} media manager serves only {ContentKinds[0]}.");
    }
}

public static class ArrMediaManagerModule
{
    /// <summary>The built-in media managers <c>sonarr</c> and <c>radarr</c> (registry order: Sonarr, then Radarr).</summary>
    public static IServiceCollection AddArrMediaManager(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IBuiltInMediaManager>(sp => ActivatorUtilities.CreateInstance<ArrMediaManager>(sp, ArrKind.Sonarr));
        services.AddSingleton<IBuiltInMediaManager>(sp => ActivatorUtilities.CreateInstance<ArrMediaManager>(sp, ArrKind.Radarr));
        return services;
    }
}
