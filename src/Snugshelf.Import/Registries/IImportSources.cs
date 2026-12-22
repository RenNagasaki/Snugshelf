using System.Diagnostics.CodeAnalysis;
using Snugshelf.Core.Import;
using Snugshelf.Core.Import.Registry;
using Snugshelf.Import.SelfImport;
using Snugshelf.Import.Watchlists;

namespace Snugshelf.Import.Registries;

/// <summary>
/// An available import source type in the shapes the import consumers use (decision 12): the history source and the
/// optional capabilities (<c>null</c> when the type does not offer one). An addon's parts come guarded by the host; a
/// built-in's come unwrapped.
/// </summary>
public sealed record ImportSourceHandle(
    ImportSourceTypeInfo Info,
    IWatchHistorySource Source,
    IWatchlistSource? Watchlists,
    ISourceAccountProfiles? AccountProfiles,
    ISelfImportSource? SelfImport)
{
    public string Type => Info.Type;

    public string AddonId => Info.AddonId;
}

/// <summary>
/// The import sources of this start as instances (decision 12, implemented by the host), only for types available in
/// the given snapshot (take one with <see cref="IImportSourceSnapshots"/> per request, run or sync pass). Whether a type
/// is unknown or only unavailable: <see cref="IImportSourceRegistry"/>. Every member throws before the freeze.
/// </summary>
public interface IImportSources
{
    /// <summary>The available types in registry order (built-ins first).</summary>
    IReadOnlyList<string> Types(ImportSourceSnapshot snapshot);

    /// <summary>The handle of <paramref name="type"/>; <c>false</c> when the type is not registered or not available in <paramref name="snapshot"/>.</summary>
    bool TryGet(string type, ImportSourceSnapshot snapshot, [NotNullWhen(true)] out ImportSourceHandle? handle);
}
