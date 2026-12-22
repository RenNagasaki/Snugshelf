using Snugshelf.Addons.Abstractions.Imports;

namespace Snugshelf.Import.Registries;

/// <summary>
/// A built-in import source (decisions 12 and 18): the contract source and its optional contract capabilities plus the
/// addon id it is listed under and its stored type (a bare name, no addon prefix). Registered as a singleton in registry
/// order; the host builds the <see cref="ImportSourceHandle"/> from it with <see cref="ContractImportSourceAdapter"/> and
/// runs it without the addon guard.
/// </summary>
public interface IBuiltInImportSource
{
    string AddonId { get; }

    string Type { get; }

    IImportSource Source { get; }

    IImportWatchlists? Watchlists { get; }

    IImportAccountProfiles? AccountProfiles { get; }

    IImportSelfImport? SelfImport { get; }

    /// <summary>Off: the host leaves the source out of the registry for this start (the test source, decision 12).</summary>
    bool Enabled => true;
}
