namespace Snugshelf.Core.Integrations.Registries;

/// <summary>
/// What a request backend accepts for one content kind, copied from the backend at load: titles of
/// <see cref="ProviderIds"/>, looked up also by <see cref="AlternateProviderIds"/>; a title without an id of every
/// <see cref="RequiredAlternateProviderIds"/> provider cannot be requested.
/// </summary>
public sealed record ServiceCatalogueSupport(
    string ContentKind,
    IReadOnlyList<string> ProviderIds,
    IReadOnlyList<string> AlternateProviderIds,
    IReadOnlyList<string> RequiredAlternateProviderIds);

/// <summary>
/// A registered request backend or media manager as Core sees it (decision 13): the owning addon (a built-in names its
/// own addon id), the service kind, every point the addon registers for that kind at this start (canonical order), the
/// content kinds of this point's implementation and, for a request backend, its catalogue support (empty for a manager).
/// </summary>
public sealed record ServicePointInfo(
    string AddonId,
    string Kind,
    IReadOnlyList<string> Points,
    IReadOnlyList<string> ContentKinds,
    bool BuiltIn,
    IReadOnlyList<ServiceCatalogueSupport> CatalogueSupport);

/// <summary>
/// Which addons serve the service points at one moment (ADDONS.md 9.2): loaded in this start, enabled now and listing
/// <c>requestBackends</c> or <c>mediaManagers</c> in <c>contributes</c>. Built-ins always count and are not listed here.
/// Take one per request, run or sync pass and pass it on.
/// </summary>
public sealed class ServiceSnapshot(IReadOnlySet<string> requestBackendAddons, IReadOnlySet<string> mediaManagerAddons)
{
    public static ServiceSnapshot None { get; } = new(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Whether the addon <paramref name="addonId"/> serves <paramref name="point"/> now (built-ins are not asked here).</summary>
    public bool IsAddonAvailable(string point, string addonId) => point switch
    {
        ServicePoints.RequestBackend => requestBackendAddons.Contains(addonId),
        ServicePoints.MediaManager => mediaManagerAddons.Contains(addonId),
        _ => throw new ArgumentOutOfRangeException(nameof(point), point, "Not a service point."),
    };
}

/// <summary>Takes a <see cref="ServiceSnapshot"/> (the host: <c>IAddonAvailability</c> for both service points).</summary>
public interface IServiceSnapshots
{
    Task<ServiceSnapshot> TakeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The registrations of one service point at this start: built-ins first, then addons by addon id and registration
/// order. Frozen once right after start step 8a; every member throws <see cref="InvalidOperationException"/> before.
/// </summary>
public interface IServicePointRegistry
{
    /// <summary><see cref="ServicePoints.RequestBackend"/> or <see cref="ServicePoints.MediaManager"/>.</summary>
    string Point { get; }

    bool IsFrozen { get; }

    IReadOnlyList<ServicePointInfo> All { get; }

    ServicePointInfo? Find(string addonId, string kind);

    /// <summary>The registrations whose addon is available in <paramref name="snapshot"/> (built-ins always), in registry order.</summary>
    IReadOnlyList<ServicePointInfo> Available(ServiceSnapshot snapshot);

    /// <summary>
    /// The registration that serves a service row now: the row has the point in <paramref name="storedPoints"/>, its kind is
    /// registered for its addon and the addon is available; <c>null</c> otherwise. The point implementation's own activity
    /// (a backend's <c>IsActive</c>) is not part of it.
    /// </summary>
    ServicePointInfo? AvailableFor(ServiceSnapshot snapshot, string addonId, string kind, string? storedPoints);
}

/// <summary>The request backends of this start (decision 13); the instances: <c>Snugshelf.Integrations</c> <c>IRequestBackends</c>.</summary>
public interface IRequestBackendRegistry : IServicePointRegistry;

/// <summary>The media managers of this start (decision 13); the instances: <c>Snugshelf.Cleanup</c> <c>IMediaManagers</c>.</summary>
public interface IMediaManagerRegistry : IServicePointRegistry;

/// <summary>The frozen registrations of one point; the host freezes it after loading the addons.</summary>
public abstract class ServicePointRegistry(string point) : IServicePointRegistry
{
    private Frozen? _frozen;

    public string Point { get; } = ServicePoints.IsPoint(point) ? point : throw new ArgumentOutOfRangeException(nameof(point), point, "Not a service point.");

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<ServicePointInfo> All => State.Infos;

    public ServicePointInfo? Find(string addonId, string kind)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        ArgumentNullException.ThrowIfNull(kind);
        return State.ByKey.GetValueOrDefault((addonId, kind));
    }

    public IReadOnlyList<ServicePointInfo> Available(ServiceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. State.Infos.Where(i => IsAvailable(snapshot, i))];
    }

    public ServicePointInfo? AvailableFor(ServiceSnapshot snapshot, string addonId, string kind, string? storedPoints)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!ServicePoints.Has(storedPoints, Point))
            return null;
        return Find(addonId, kind) is { } info && IsAvailable(snapshot, info) ? info : null;
    }

    /// <summary>Fixes the registrations of this start; throws for an (addon, kind) registered twice and when called twice.</summary>
    public void Freeze(IReadOnlyList<ServicePointInfo> infos)
    {
        ArgumentNullException.ThrowIfNull(infos);
        var byKey = new Dictionary<(string, string), ServicePointInfo>();
        foreach (var info in infos)
        {
            ArgumentNullException.ThrowIfNull(info);
            if (!byKey.TryAdd((info.AddonId, info.Kind), info))
                throw new InvalidOperationException($"The {Point} of kind '{info.Kind}' of {info.AddonId} is registered twice.");
        }
        if (Interlocked.CompareExchange(ref _frozen, new Frozen([.. infos], byKey), null) is not null)
            throw new InvalidOperationException($"The {Point} registry is frozen already.");
    }

    private bool IsAvailable(ServiceSnapshot snapshot, ServicePointInfo info) => info.BuiltIn || snapshot.IsAddonAvailable(Point, info.AddonId);

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException($"The {Point} registry is read before start step 8a froze it.");

    private sealed record Frozen(IReadOnlyList<ServicePointInfo> Infos, IReadOnlyDictionary<(string AddonId, string Kind), ServicePointInfo> ByKey);
}

public sealed class RequestBackendRegistry() : ServicePointRegistry(ServicePoints.RequestBackend), IRequestBackendRegistry;

public sealed class MediaManagerRegistry() : ServicePointRegistry(ServicePoints.MediaManager), IMediaManagerRegistry;
