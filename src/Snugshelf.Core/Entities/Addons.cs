namespace Snugshelf.Core.Entities;

/// <summary>Load state of an addon (ADDONS.md 4.2), stored as the spec spelling (<see cref="AddonStatusNames"/>).</summary>
public enum AddonStatus
{
    Loaded,
    Failed,
    Disabled,
    Missing,
}

public static class AddonStatusNames
{
    public const string Loaded = "loaded";
    public const string Failed = "failed";
    public const string Disabled = "disabled";
    public const string Missing = "missing";

    public const int MaxLength = 10;

    public static string ToName(AddonStatus status) => status switch
    {
        AddonStatus.Loaded => Loaded,
        AddonStatus.Failed => Failed,
        AddonStatus.Disabled => Disabled,
        AddonStatus.Missing => Missing,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public static AddonStatus FromName(string name) => name switch
    {
        Loaded => AddonStatus.Loaded,
        Failed => AddonStatus.Failed,
        Disabled => AddonStatus.Disabled,
        Missing => AddonStatus.Missing,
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

    public string? TrustedPublisherKey { get; set; }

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
