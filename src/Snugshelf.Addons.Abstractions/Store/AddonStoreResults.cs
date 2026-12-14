namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>Outcome of a store write or delete; the store never throws for these.</summary>
public enum AddonStoreStatus
{
    Ok,

    /// <summary>The key does not exist (delete, or a write that expected a version).</summary>
    NotFound,

    /// <summary>The stored version is not the expected one (optimistic concurrency).</summary>
    Conflict,

    /// <summary>
    /// The value is over 256 KiB or the addon's total would exceed <c>Addons:StoreLimitMiB</c>; pass it on with
    /// <c>AddonResult.StoreLimit()</c> (problem <c>addon.store_limit</c>).
    /// </summary>
    StoreLimit,
}

/// <summary>Outcome of <see cref="IAddonStore.SetAsync"/>; <see cref="Version"/> is the new version on <see cref="AddonStoreStatus.Ok"/>.</summary>
public sealed record AddonStoreWriteResult(AddonStoreStatus Status, long? Version = null)
{
    public bool IsOk => Status == AddonStoreStatus.Ok;
}

/// <summary>Values for the expected version of a write.</summary>
public static class AddonStoreVersions
{
    /// <summary>The write succeeds only when the key does not exist yet.</summary>
    public const long Absent = -1;
}
