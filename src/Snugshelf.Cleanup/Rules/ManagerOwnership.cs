using Microsoft.EntityFrameworkCore;
using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Cleanup.Managers;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations.Registries;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Data;
using Snugshelf.Data.Integrations;

namespace Snugshelf.Cleanup.Rules;

/// <summary>
/// Ownership across every media manager (plan <c>m8-ext-requests-managers</c> decision 10, D145), one place for the
/// deletion action and the matcher. A service counts while its row has the point <c>media-manager</c> and its manager is
/// available (<see cref="IMediaManagerRegistry.AvailableFor"/>); a manager row without an available manager counts as a
/// service that does not answer, for every content kind.
/// </summary>
public sealed class ManagerOwnership(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IMediaManagerRegistry registry,
    IMediaManagers managers,
    IServiceSnapshots snapshots,
    ILibraryTypeRegistry libraryTypes)
{
    /// <summary>The media manager services of this moment (one availability snapshot).</summary>
    public async Task<ManagerServiceSet> LoadServicesAsync(CancellationToken cancellationToken)
    {
        var snapshot = await snapshots.TakeAsync(cancellationToken).ConfigureAwait(false);
        List<ExternalService> rows;
        await using (var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            rows = await db.ExternalServices.AsNoTracking().OrderBy(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        return ManagerServiceSet.Build(rows, registry, managers, snapshot);
    }

    /// <summary>One snapshot per available manager serving <paramref name="contentKind"/>, combined.</summary>
    public static async Task<ManagerOwnershipSnapshot> LoadSnapshotAsync(ManagerServiceSet services, string contentKind, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var parts = new List<IOwnershipSnapshot>();
        foreach (var (manager, records) in services.Serving(contentKind))
        {
            if (records.Count > 0)
                parts.Add(await manager.LoadSnapshotAsync(records, contentKind, cancellationToken).ConfigureAwait(false));
        }
        return new ManagerOwnershipSnapshot(parts, services);
    }

    /// <summary>The content kind key of libraries of <paramref name="libraryType"/>, <c>null</c> for types without one (clips).</summary>
    public string? ContentKindOf(string libraryType) =>
        libraryTypes.ContentKindOf(libraryType) is { } kind ? ExternalContentKinds.ToKey(kind) : null;

    /// <summary>
    /// Whether a rule deleting through the managers may be armed for <paramref name="libraries"/>: a manager row without an
    /// available manager, or a library whose content kind no available manager serves, gives
    /// <c>cleanup.rule.manager_unavailable</c>; a library without a content kind or that no service covers gives
    /// <c>cleanup.rule.arr_missing</c>; uncovered while a service did not answer gives <c>cleanup.arr_unavailable</c>.
    /// </summary>
    public async Task<string?> CheckArmAsync(IReadOnlyList<Library> libraries, IReadOnlyList<LibraryFolder> folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(folders);
        var services = await LoadServicesAsync(cancellationToken).ConfigureAwait(false);
        return await CheckArmAsync(services, libraries.Select(l => (l, ContentKindOf(l.Type))).ToList(), folders, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><see cref="CheckArmAsync(IReadOnlyList{Library}, IReadOnlyList{LibraryFolder}, CancellationToken)"/> with the services and content kinds given.</summary>
    public static async Task<string?> CheckArmAsync(ManagerServiceSet services, IReadOnlyList<(Library Library, string? ContentKind)> libraries,
        IReadOnlyList<LibraryFolder> folders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(folders);
        if (services.Blocks(libraries.Select(l => l.ContentKind)))
            return CleanupErrors.RuleManagerUnavailable;

        var coverage = new Dictionary<Guid, (bool Covered, bool Complete)>();
        foreach (var group in libraries.Where(l => l.ContentKind is not null).GroupBy(l => l.ContentKind!, StringComparer.Ordinal))
        {
            var asked = group.Select(l => new ManagerLibrary(l.Library.Id, [.. folders.Where(f => f.LibraryId == l.Library.Id).Select(f => f.Path)])).ToList();
            foreach (var library in asked)
                coverage[library.Id] = (false, true);
            foreach (var (manager, records) in services.Serving(group.Key))
            {
                if (records.Count == 0)
                    continue;
                var rows = (await manager.GetCoverageAsync(records, group.Key, asked, cancellationToken).ConfigureAwait(false))
                    .GroupBy(c => c.LibraryId).ToDictionary(g => g.Key, g => g.First());
                foreach (var library in asked)
                {
                    var (covered, complete) = coverage[library.Id];
                    coverage[library.Id] = rows.TryGetValue(library.Id, out var row)
                        ? (covered || row.ServiceIds.Count > 0, complete && row.Complete)
                        : (covered, false);
                }
            }
        }

        string? code = null;
        foreach (var (library, kind) in libraries)
        {
            if (kind is null)
                return CleanupErrors.RuleArrMissing;
            var (covered, complete) = coverage[library.Id];
            if (covered)
                continue;
            if (complete)
                return CleanupErrors.RuleArrMissing;
            code = CleanupErrors.ArrUnavailable;
        }
        return code;
    }
}

/// <summary>An available media manager service: its record for the manager calls, its addon and the manager.</summary>
public sealed record ManagerService(ServiceRecord Record, string AddonId, IMediaManager Manager);

/// <summary>
/// The media manager services of one moment: the rows with the point <c>media-manager</c> split into those whose manager
/// is available (by manager in registry order, then by service id) and those whose manager is not.
/// </summary>
public sealed class ManagerServiceSet
{
    private readonly IReadOnlyList<(ServicePointInfo Info, IMediaManager Manager, IReadOnlyList<ServiceRecord> Records)> _managers;
    private readonly Dictionary<Guid, ManagerService> _byId;

    private ManagerServiceSet(IReadOnlyList<(ServicePointInfo, IMediaManager, IReadOnlyList<ServiceRecord>)> managers,
        IReadOnlyList<ManagerServiceState> unavailable, IReadOnlyDictionary<Guid, string> names)
    {
        _managers = managers;
        _byId = managers.SelectMany(m => m.Item3.Select(r => new ManagerService(r, m.Item1.AddonId, m.Item2))).ToDictionary(s => s.Record.Id);
        Unavailable = unavailable;
        Names = names;
    }

    /// <summary>The code of a row without an available manager in <see cref="Unavailable"/>.</summary>
    public const string UnavailableCode = "manager_unavailable";

    /// <summary>Manager rows whose manager is not available, as services that did not answer.</summary>
    public IReadOnlyList<ManagerServiceState> Unavailable { get; }

    public bool HasUnavailable => Unavailable.Count > 0;

    /// <summary>The name of every manager row, available or not.</summary>
    public IReadOnlyDictionary<Guid, string> Names { get; }

    public static ManagerServiceSet Build(IReadOnlyList<ExternalService> rows, IMediaManagerRegistry registry, IMediaManagers managers, ServiceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(managers);
        ArgumentNullException.ThrowIfNull(snapshot);
        var managerRows = rows.Where(r => ServicePoints.Has(r.Points, ServicePoints.MediaManager)).OrderBy(r => r.Id).ToList();
        var available = new List<(ServicePointInfo, IMediaManager, IReadOnlyList<ServiceRecord>)>();
        var served = new HashSet<Guid>();
        foreach (var info in registry.Available(snapshot))
        {
            if (managers.For(info.AddonId, info.Kind) is not { } manager)
                continue;
            var mine = managerRows.Where(r => r.AddonId == info.AddonId && r.Kind == info.Kind).ToList();
            served.UnionWith(mine.Select(r => r.Id));
            available.Add((info, manager, [.. mine.Select(managers.Record)]));
        }
        var unavailable = managerRows.Where(r => !served.Contains(r.Id)).Select(r => new ManagerServiceState(r.Id, false, UnavailableCode)).ToList();
        return new ManagerServiceSet(available, unavailable, managerRows.ToDictionary(r => r.Id, r => r.Name));
    }

    /// <summary>The available service <paramref name="serviceId"/>; <c>null</c> when it is unknown or its manager is not available.</summary>
    public ManagerService? Find(Guid serviceId) => _byId.GetValueOrDefault(serviceId);

    /// <summary>Whether an available manager serves <paramref name="contentKind"/>.</summary>
    public bool Serves(string contentKind) => _managers.Any(m => m.Info.ContentKinds.Contains(contentKind, StringComparer.Ordinal));

    /// <summary>
    /// Whether a rule depending on manager ownership over libraries of <paramref name="contentKinds"/> cannot be served now:
    /// a manager row without an available manager, or a content kind no available manager serves (<c>null</c> = a type
    /// without one, which no manager serves anyway and which the library checks handle).
    /// </summary>
    public bool Blocks(IEnumerable<string?> contentKinds)
    {
        ArgumentNullException.ThrowIfNull(contentKinds);
        return HasUnavailable || contentKinds.Any(kind => kind is not null && !Serves(kind));
    }

    /// <summary>The available managers serving <paramref name="contentKind"/> in registry order, each with its services (may be none).</summary>
    public IReadOnlyList<(IMediaManager Manager, IReadOnlyList<ServiceRecord> Services)> Serving(string contentKind) =>
        [.. _managers.Where(m => m.Info.ContentKinds.Contains(contentKind, StringComparer.Ordinal)).Select(m => (m.Manager, m.Records))];

}

/// <summary>
/// The composite ownership of one content kind (decision 10): <see cref="Complete"/> when every manager's snapshot is
/// complete and no manager row lacks its manager. A path owned by exactly one service is <c>Owned</c>, by two or more
/// (an <c>Ambiguous</c> answer counts as two) <c>Ambiguous</c>; otherwise any <c>Unknown</c> or a manager row without its
/// manager gives <c>Unknown</c>; else <c>None</c>. Not thread-safe: one caller at a time.
/// </summary>
public sealed class ManagerOwnershipSnapshot : IOwnershipSnapshot
{
    private readonly IReadOnlyList<IOwnershipSnapshot> _parts;
    private readonly ManagerServiceSet _services;

    internal ManagerOwnershipSnapshot(IReadOnlyList<IOwnershipSnapshot> parts, ManagerServiceSet services)
    {
        _parts = parts;
        _services = services;
        Services = [.. parts.SelectMany(p => p.Services), .. services.Unavailable];
    }

    public bool Complete => !_services.HasUnavailable && _parts.All(p => p.Complete);

    public IReadOnlyList<ManagerServiceState> Services { get; }

    /// <summary>The name of a service of the snapshot for messages; the id when the row is gone.</summary>
    public string NameOf(Guid serviceId) => _services.Names.GetValueOrDefault(serviceId) ?? serviceId.ToString("D");

    public async Task<IReadOnlyList<OwnershipResult>> ResolveAsync(IReadOnlyList<OwnershipQuery> queries, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        var answers = new List<IReadOnlyList<OwnershipResult>>(_parts.Count);
        foreach (var part in _parts)
            answers.Add(await part.ResolveAsync(queries, cancellationToken).ConfigureAwait(false));
        return [.. queries.Select((_, i) => Combine(answers.Select(a => a[i]).ToList(), _services.HasUnavailable))];
    }

    /// <summary>The rule of decision 10 for one path over the answers of every manager.</summary>
    public static OwnershipResult Combine(IReadOnlyList<OwnershipResult> answers, bool unavailableRows)
    {
        ArgumentNullException.ThrowIfNull(answers);
        var owned = answers.Where(a => a.Status == OwnershipStatus.Owned).ToList();
        var owners = owned.Count + (2 * answers.Count(a => a.Status == OwnershipStatus.Ambiguous));
        if (owners >= 2)
            return OwnershipResult.Ambiguous;
        if (owners == 1)
            return owned[0];
        return unavailableRows || answers.Any(a => a.Status == OwnershipStatus.Unknown) ? OwnershipResult.Unknown : OwnershipResult.None;
    }

    public bool? IsMonitored(Guid serviceId, string entryKey) => PartOf(serviceId)?.IsMonitored(serviceId, entryKey);

    public Task<ManagerCallResult<IReadOnlyList<ManagerMonitorState>>> GetMonitoredAsync(Guid serviceId, IReadOnlyList<ManagerMonitorRef> references,
        CancellationToken cancellationToken) =>
        PartOf(serviceId)?.GetMonitoredAsync(serviceId, references, cancellationToken)
        ?? Task.FromResult(ManagerCallResult<IReadOnlyList<ManagerMonitorState>>.Unavailable(ManagerServiceSet.UnavailableCode));

    private IOwnershipSnapshot? PartOf(Guid serviceId) => _parts.FirstOrDefault(p => p.Services.Any(s => s.ServiceId == serviceId));
}
