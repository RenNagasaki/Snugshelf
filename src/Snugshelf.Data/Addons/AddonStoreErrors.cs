namespace Snugshelf.Data.Addons;

/// <summary>Problem and job codes of the addon store and of addon failures inside core operations (ADDONS.md 6.2).</summary>
public static class AddonStoreErrors
{
    /// <summary>A value over 256 KiB or a write over the addon's total limit.</summary>
    public const string StoreLimit = "addon.store_limit";

    /// <summary>The expected <c>Version</c> did not match, or the key exists while an absent one was expected.</summary>
    public const string Conflict = "addon.store_conflict";

    public const string NotFound = "addon.store_not_found";

    /// <summary>
    /// An addon callback threw inside a core operation (purge, library deletion, merge, user deletion); notice and job
    /// error code, the addon id goes into the notice scope and the job result.
    /// </summary>
    public const string Failed = "addon.failed";
}
