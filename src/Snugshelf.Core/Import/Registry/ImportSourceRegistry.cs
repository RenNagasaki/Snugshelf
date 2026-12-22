namespace Snugshelf.Core.Import.Registry;

/// <summary>
/// The import source types of this start (decision 12): built-ins first, then addons by addon id and registration
/// order. Frozen once in start step 8a; every member throws <see cref="InvalidOperationException"/> before. The
/// instances: <c>Snugshelf.Import</c> <c>IImportSources</c>.
/// </summary>
public interface IImportSourceRegistry
{
    bool IsFrozen { get; }

    IReadOnlyList<ImportSourceTypeInfo> All { get; }

    /// <summary>The registration of <paramref name="type"/> at this start, available or not; <c>null</c> for a type never registered.</summary>
    ImportSourceTypeInfo? Find(string type);

    /// <summary>The registrations whose addon is available in <paramref name="snapshot"/> (built-ins always), in registry order.</summary>
    IReadOnlyList<ImportSourceTypeInfo> Available(ImportSourceSnapshot snapshot);

    /// <summary>The registration of <paramref name="type"/> when its addon is available in <paramref name="snapshot"/>; <c>null</c> otherwise.</summary>
    ImportSourceTypeInfo? AvailableFor(ImportSourceSnapshot snapshot, string type);
}

/// <summary>The frozen import source types; the host freezes it after loading the addons.</summary>
public sealed class ImportSourceRegistry : IImportSourceRegistry
{
    private Frozen? _frozen;

    public bool IsFrozen => Volatile.Read(ref _frozen) is not null;

    public IReadOnlyList<ImportSourceTypeInfo> All => State.Infos;

    public ImportSourceTypeInfo? Find(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return State.ByType.GetValueOrDefault(type);
    }

    public IReadOnlyList<ImportSourceTypeInfo> Available(ImportSourceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return [.. State.Infos.Where(i => IsAvailable(snapshot, i))];
    }

    public ImportSourceTypeInfo? AvailableFor(ImportSourceSnapshot snapshot, string type)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Find(type) is { } info && IsAvailable(snapshot, info) ? info : null;
    }

    /// <summary>
    /// Fixes the types of this start; throws for a type registered twice, an unknown capability and when called twice.
    /// </summary>
    public void Freeze(IReadOnlyList<ImportSourceTypeInfo> infos)
    {
        ArgumentNullException.ThrowIfNull(infos);
        var byType = new Dictionary<string, ImportSourceTypeInfo>(StringComparer.Ordinal);
        foreach (var info in infos)
        {
            ArgumentNullException.ThrowIfNull(info);
            if (info.Capabilities.FirstOrDefault(c => !ImportSourceCapabilities.IsCapability(c)) is { } unknown)
                throw new InvalidOperationException($"The import source type '{info.Type}' of {info.AddonId} names the unknown capability '{unknown}'.");
            if (!byType.TryAdd(info.Type, info))
                throw new InvalidOperationException($"The import source type '{info.Type}' is registered twice.");
        }
        if (Interlocked.CompareExchange(ref _frozen, new Frozen([.. infos], byType), null) is not null)
            throw new InvalidOperationException("The import source registry is frozen already.");
    }

    private static bool IsAvailable(ImportSourceSnapshot snapshot, ImportSourceTypeInfo info) =>
        info.BuiltIn || snapshot.IsAddonAvailable(info.AddonId);

    private Frozen State => Volatile.Read(ref _frozen)
        ?? throw new InvalidOperationException("The import source registry is read before start step 8a froze it.");

    private sealed record Frozen(IReadOnlyList<ImportSourceTypeInfo> Infos, IReadOnlyDictionary<string, ImportSourceTypeInfo> ByType);
}
