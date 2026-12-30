using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;

namespace Snugshelf.Addons.Arr;

/// <summary>
/// The instances of a library's kind whose mapped root folders lie under or contain one of its folders (D145);
/// <see cref="Complete"/> is <c>false</c> when an instance of the kind did not answer, <see cref="Kind"/> <c>null</c> for a
/// library *arr does not fill.
/// </summary>
internal sealed record ArrLibraryCoverage(Guid LibraryId, ArrKind? Kind, IReadOnlyList<Guid> InstanceIds, bool Complete);

/// <summary>
/// Ownership and coverage of the services the caller passes (D145): one bulk call per instance for a snapshot, one
/// <c>GET /api/v3/rootfolder</c> per instance for the coverage. Instances are asked at the same time, results are in id order.
/// </summary>
internal sealed partial class ArrOwnershipService(
    IAddonServices host, ArrServiceOpener opener, ArrApi api, ArrEntryLoader loader, ArrBudget budget, ILogger<ArrOwnershipService> logger)
{
    /// <summary>Entries of <paramref name="services"/>, placed under the folders of every library of <paramref name="kind"/>.</summary>
    public async Task<ArrOwnershipSnapshot> LoadAsync(IReadOnlyList<ServiceRecord> services, ArrKind kind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var scope = budget.Start(ArrCallKind.Work, cancellationToken);
        var libraries = await host.ListLibrariesAsync(cancellationToken).ConfigureAwait(false);
        var folders = ArrLibraryFolders.FoldersOf(libraries.Select(l => ArrKindLibrary.Of(l.Id, l.ContentKind, l.Folders)), kind);
        var instances = await Task.WhenAll(services.OrderBy(s => s.Id).Select(s => LoadAsync(s, folders, scope, cancellationToken))).ConfigureAwait(false);
        foreach (var (service, loaded) in instances.Where(i => i.Loaded.State != ArrInstanceState.Ok))
            LogNotOk(logger, service.Id, loaded.State, loaded.Code);
        return new ArrOwnershipSnapshot(kind, instances, folders, api, loader, budget, logger);
    }

    /// <summary>The coverage the host waits for, with its time limit. <paramref name="libraries"/> are of the kind of the services.</summary>
    public async Task<IReadOnlyList<ManagerCoverage>> GetCoverageAsync(IReadOnlyList<ServiceRecord> services, IReadOnlyList<ManagerLibrary> libraries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraries);
        using var scope = budget.Start(ArrCallKind.Options, cancellationToken);
        var roots = await LoadRootsAsync(services, scope, cancellationToken).ConfigureAwait(false);
        return [.. libraries.Select(library =>
        {
            var (covering, complete) = Cover(library.Folders, roots);
            return new ManagerCoverage(library.Id, covering, complete);
        })];
    }

    /// <summary>
    /// The coverage of every library for the operation, which has no time limit of its own: libraries in the given order, each with
    /// the services of its kind; the services of a kind without a library are not asked.
    /// </summary>
    public async Task<IReadOnlyList<ArrLibraryCoverage>> GetLibraryCoverageAsync(IReadOnlyList<ServiceRecord> services, IReadOnlyList<ArrKindLibrary> libraries,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraries);
        var kinds = libraries.Select(l => l.Kind).OfType<ArrKind>().ToHashSet();
        var roots = await LoadRootsAsync([.. services.Where(s => kinds.Contains(ArrKinds.Parse(s.Kind)))], null, cancellationToken).ConfigureAwait(false);
        return [.. libraries.Select(library =>
        {
            if (library.Kind is not { } kind)
                return new ArrLibraryCoverage(library.LibraryId, null, [], true);
            var (covering, complete) = Cover(library.Folders, [.. roots.Where(r => r.Kind == kind)]);
            return new ArrLibraryCoverage(library.LibraryId, kind, covering, complete);
        })];
    }

    private async Task<(ArrOpenedService Service, ArrLoadedInstance Loaded)> LoadAsync(ServiceRecord service, IReadOnlyList<string> folders, ArrBudgetScope scope,
        CancellationToken cancellationToken)
    {
        var opened = await opener.OpenAsync(service, scope, cancellationToken).ConfigureAwait(false);
        if (opened.Code is { } code)
        {
            var state = code == ArrErrors.ApiKeyUnreadable ? ArrInstanceState.KeyUnreadable : ArrInstanceState.Unreachable;
            return (opened, ArrLoadedInstance.Failed(opened.Instance, state, code));
        }
        try
        {
            return (opened, await scope.RunAsync(token => loader.LoadAsync(opened.Instance, folders, token)).ConfigureAwait(false));
        }
        catch (ArrApiException e)
        {
            return (opened, ArrLoadedInstance.Failed(opened.Instance, ArrInstanceState.Unreachable, e.Code));
        }
    }

    private Task<InstanceRoots[]> LoadRootsAsync(IReadOnlyList<ServiceRecord> services, ArrBudgetScope? scope, CancellationToken cancellationToken)
    {
        return Task.WhenAll(services.OrderBy(s => s.Id).Select(RootsAsync));

        async Task<InstanceRoots> RootsAsync(ServiceRecord service)
        {
            var instance = (await opener.OpenAsync(service, scope, cancellationToken).ConfigureAwait(false)).Instance;
            IReadOnlyList<string>? mapped;
            try
            {
                mapped = scope is null
                    ? await loader.LoadRootFoldersAsync(instance, cancellationToken).ConfigureAwait(false)
                    : await scope.RunAsync(token => loader.LoadRootFoldersAsync(instance, token)).ConfigureAwait(false);
            }
            catch (ArrApiException)
            {
                mapped = null;
            }
            return new InstanceRoots(instance.Id, instance.Kind, mapped);
        }
    }

    private static (IReadOnlyList<Guid> Covering, bool Complete) Cover(IReadOnlyList<string> folders, IReadOnlyList<InstanceRoots> instances) =>
        ([.. instances.Where(i => i.Roots is { } roots && roots.Any(root => folders.Any(folder => Covers(root, folder)))).Select(i => i.Id)],
            instances.All(i => i.Roots is not null));

    private static bool Covers(string root, string folder) => LocalPaths.IsUnder(root, folder) || LocalPaths.IsUnder(folder, root);

    [LoggerMessage(Level = LogLevel.Warning, Message = "*arr instance {InstanceId} is {State} ({Code}), ownership snapshot incomplete")]
    private static partial void LogNotOk(ILogger logger, Guid instanceId, ArrInstanceState state, string? code);

    /// <summary>The mapped root folders of an instance, <c>null</c> when it did not answer.</summary>
    private sealed record InstanceRoots(Guid Id, ArrKind Kind, IReadOnlyList<string>? Roots);
}
