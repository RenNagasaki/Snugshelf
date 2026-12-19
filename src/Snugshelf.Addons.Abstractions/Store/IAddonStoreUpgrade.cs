namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// Migrates the addon's stored data between store schema versions (manifest <c>storeSchemaVersion</c>, ADDONS.md 6.2).
/// Runs at load in one transaction when the stored version is lower; an exception rolls back and refuses the addon.
/// Registered with <c>SetStoreUpgrade</c>.
/// </summary>
public interface IAddonStoreUpgrade
{
    /// <summary>Brings every row from version <paramref name="from"/> to <paramref name="to"/>, through <paramref name="store"/> only.</summary>
    Task UpgradeAsync(int from, int to, IAddonStore store, CancellationToken cancellationToken);
}
