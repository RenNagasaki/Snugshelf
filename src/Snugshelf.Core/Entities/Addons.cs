namespace Snugshelf.Core.Entities;

/// <summary>Load state of an addon (ADDONS.md 4.2), stored as the spec spelling (<see cref="AddonStatusNames"/>).</summary>
public enum AddonStatus
{
    Loaded,
    Failed,
    Disabled,
    Missing,

    /// <summary>Installed or reinstalled; loads at the next start (ADDONS.md 7).</summary>
    Installed,

    /// <summary>Unsigned (or its key lost trust) and not confirmed by an admin yet; never loads until confirmed.</summary>
    AwaitingConfirmation,
}

public static class AddonStatusNames
{
    public const string Loaded = "loaded";
    public const string Failed = "failed";
    public const string Disabled = "disabled";
    public const string Missing = "missing";
    public const string Installed = "installed";
    public const string AwaitingConfirmation = "awaiting-confirmation";

    public const int MaxLength = 32;

    public static string ToName(AddonStatus status) => status switch
    {
        AddonStatus.Loaded => Loaded,
        AddonStatus.Failed => Failed,
        AddonStatus.Disabled => Disabled,
        AddonStatus.Missing => Missing,
        AddonStatus.Installed => Installed,
        AddonStatus.AwaitingConfirmation => AwaitingConfirmation,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static AddonStatus FromName(string name) => name switch
    {
        Loaded => AddonStatus.Loaded,
        Failed => AddonStatus.Failed,
        Disabled => AddonStatus.Disabled,
        Missing => AddonStatus.Missing,
        Installed => AddonStatus.Installed,
        AwaitingConfirmation => AddonStatus.AwaitingConfirmation,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}

/// <summary>Scope of an addon store row (ADDONS.md 6.2), stored as the spec spelling (<see cref="AddonDataScopeNames"/>).</summary>
public enum AddonDataScope
{
    Global,
    Library,
    Item,
    User,
    UserItem,
}

public static class AddonDataScopeNames
{
    public const string Global = "global";
    public const string Library = "library";
    public const string Item = "item";
    public const string User = "user";
    public const string UserItem = "user-item";

    public const int MaxLength = 10;

    public static string ToName(AddonDataScope scope) => scope switch
    {
        AddonDataScope.Global => Global,
        AddonDataScope.Library => Library,
        AddonDataScope.Item => Item,
        AddonDataScope.User => User,
        AddonDataScope.UserItem => UserItem,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
    };

    public static AddonDataScope FromName(string name) => name switch
    {
        Global => AddonDataScope.Global,
        Library => AddonDataScope.Library,
        Item => AddonDataScope.Item,
        User => AddonDataScope.User,
        UserItem => AddonDataScope.UserItem,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}

/// <summary>
/// Core table of every known addon (ADDONS.md 4.2, D160): what is installed, whether it is enabled and how its last
/// load went. Display data of the last loaded manifest stays, so a missing addon still shows its name.
/// </summary>
public sealed class AddonState : Entity, IVersioned
{
    public const int MaxAddonIdLength = 100;
    public const int MaxVersionLength = 64;
    public const int MaxReasonLength = 2000;
    public const int MaxPublisherKeyLength = 200;
    public const int MaxNamesLength = 4000;
    public const int MaxPublisherLength = 200;
    public const int MaxLicenseLength = 64;
    public const int DigestLength = 64;
    public const int MaxContributesLength = 16000;

    /// <summary>Reverse-DNS id of the manifest, lowercase.</summary>
    public required string AddonId { get; set; }

    /// <summary>Version whose extracted folder <c>/config/addons/&lt;id&gt;/&lt;version&gt;/</c> loads.</summary>
    public required string InstalledVersion { get; set; }

    /// <summary>Staged version that loads at the next start (ADDONS.md 7.3), <c>null</c> = none.</summary>
    public string? PendingVersion { get; set; }

    public bool Enabled { get; set; }

    public AddonStatus Status { get; set; }

    /// <summary>Why the addon failed or is missing, <c>null</c> when loaded.</summary>
    public string? Reason { get; set; }

    /// <summary>Fingerprint of the key that signed the installed version, <c>null</c> = unsigned.</summary>
    public string? TrustedPublisherKey { get; set; }

    /// <summary>
    /// Content digest of the installed version (lowercase SHA-256 hex), re-checked at every load; <c>null</c> = not
    /// computed yet (rows from before the installer), the next load computes and stores it.
    /// </summary>
    public string? ContentDigest { get; set; }

    /// <summary>
    /// An admin (or, for rows from before the installer, the migration) confirmed the unsigned installed version. No
    /// model default on purpose: EF would treat <c>false</c> as unset and write the default instead.
    /// </summary>
    public bool UnsignedConfirmed { get; set; }

    public string? PendingContentDigest { get; set; }

    /// <summary>Fingerprint of the key that signed the pending version, <c>null</c> = unsigned.</summary>
    public string? PendingPublisherKey { get; set; }

    public bool PendingUnsignedConfirmed { get; set; }

    /// <summary>Starts that tried the pending version without completing; 1 at a start discards it (ADDONS.md 7.3).</summary>
    public int PendingAttempts { get; set; }

    /// <summary>Removal asked for; the folder and row go at the next start.</summary>
    public bool RemovePending { get; set; }

    /// <summary>The manifest's <c>contributes</c> object of the last installed or loaded version, as JSON.</summary>
    public string? Contributes { get; set; }

    /// <summary>Newest compatible version the update check found, <c>null</c> = none.</summary>
    public string? UpdateVersion { get; set; }

    public Guid? UpdateRepositoryId { get; set; }

    public DateTimeOffset? UpdateCheckedAt { get; set; }

    public Guid? InstalledByUserId { get; set; }

    /// <summary>Schema version of the addon's stored <c>AddonData</c> rows (ADDONS.md 6.2).</summary>
    public int StoreSchemaVersion { get; set; }

    /// <summary>
    /// A restore follow-up (start step 9) ran while this addon was not loaded: its restore follow-up steps run right
    /// after its next load, then the loader clears the flag.
    /// </summary>
    public bool RestorePending { get; set; }

    /// <summary>The manifest's <c>names</c> as a JSON object by language.</summary>
    public string? Names { get; set; }

    public string? Publisher { get; set; }

    /// <summary>SPDX id of the manifest's <c>license</c>.</summary>
    public string? License { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public long Version { get; set; }
}

/// <summary>An addon repository (ADDONS.md 7.2): an https index URL an admin added; its entries are read live.</summary>
public sealed class AddonRepository : Entity, IVersioned
{
    public const int MaxUrlLength = 2000;
    public const int MaxNameLength = 200;
    public const int MaxErrorLength = 2000;

    public required string Url { get; set; }

    /// <summary>The index's <c>name</c>, read when the repository was added.</summary>
    public required string Name { get; set; }

    public DateTimeOffset? LastCheckedAt { get; set; }

    /// <summary>Why the last read failed, <c>null</c> after a successful read.</summary>
    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedByUserId { get; set; }

    public long Version { get; set; }
}

/// <summary>A trusted Ed25519 publisher key (ADDONS.md 7.3). Only trusted keys have a row; removing it ends the trust.</summary>
public sealed class AddonPublisherKey : Entity, IVersioned
{
    public const int FingerprintLength = 64;
    public const int MaxPublicKeyLength = 200;
    public const int MaxNameLength = 200;

    /// <summary>Lowercase SHA-256 hex of the SubjectPublicKeyInfo DER.</summary>
    public required string Fingerprint { get; set; }

    /// <summary>The SubjectPublicKeyInfo DER in base64.</summary>
    public required string PublicKey { get; set; }

    /// <summary>Label of the key (the repository's key id or what the admin entered), <c>null</c> = none.</summary>
    public string? Name { get; set; }

    public DateTimeOffset TrustedAt { get; set; }

    public Guid? TrustedByUserId { get; set; }

    public long Version { get; set; }
}

/// <summary>
/// One value of the addon store (ADDONS.md 6.2). The scope decides which ids are set; the database checks it
/// (<c>CK_AddonData_ScopeIds</c>), <see cref="Create"/> refuses it earlier.
/// </summary>
public sealed class AddonData : Entity, IVersioned
{
    public const int MaxKeyLength = 200;

    public required string AddonId { get; set; }

    public AddonDataScope Scope { get; set; }

    public Guid? LibraryId { get; set; }

    public Guid? ItemId { get; set; }

    public Guid? UserId { get; set; }

    public required string Key { get; set; }

    /// <summary>JSON value; the store limits it to 256 KiB.</summary>
    public required string Value { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public long Version { get; set; }

    public static AddonData Create(
        string addonId,
        AddonDataScope scope,
        string key,
        string value,
        DateTimeOffset now,
        Guid? libraryId = null,
        Guid? itemId = null,
        Guid? userId = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        if (key.Length > MaxKeyLength)
            throw new ArgumentException($"Key longer than {MaxKeyLength} characters.", nameof(key));
        var (library, item, user) = RequiredIds(scope);
        if (libraryId.HasValue != library || itemId.HasValue != item || userId.HasValue != user)
            throw new ArgumentException($"Scope {AddonDataScopeNames.ToName(scope)} does not match the given ids.", nameof(scope));
        return new AddonData
        {
            AddonId = addonId,
            Scope = scope,
            LibraryId = libraryId,
            ItemId = itemId,
            UserId = userId,
            Key = key,
            Value = value,
            UpdatedAt = now,
        };
    }

    /// <summary>Which of library, item and user id a scope requires; every other id must be empty.</summary>
    public static (bool Library, bool Item, bool User) RequiredIds(AddonDataScope scope) => scope switch
    {
        AddonDataScope.Global => (false, false, false),
        AddonDataScope.Library => (true, false, false),
        AddonDataScope.Item => (false, true, false),
        AddonDataScope.User => (false, false, true),
        AddonDataScope.UserItem => (false, true, true),
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, null),
    };
}
