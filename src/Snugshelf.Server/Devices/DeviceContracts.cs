namespace Snugshelf.Server.Devices;

/// <summary>Device platforms with a meaning for the server (D138).</summary>
public static class DevicePlatforms
{
    /// <summary>The device of an API key; a login or a device code never stores it.</summary>
    public const string ApiKey = "api-key";

    /// <summary>The WebUI; a device code start may not name it.</summary>
    public const string Web = "web";

    public const string Unknown = "unknown";
}

/// <summary>
/// API key format (D138): <c>snk1_</c> plus 43 characters base64url of 256 random bits, sent as
/// <c>Authorization: Bearer &lt;key&gt;</c>, stored as SHA-256 hex.
/// </summary>
public static class ApiKeyFormat
{
    public const string Prefix = "snk1_";

    public const int RandomBytes = 32;

    /// <summary>Base64url characters of <see cref="RandomBytes"/> without padding.</summary>
    public const int SecretLength = 43;

    public const int Length = 48;

    /// <summary>Not deleted keys per user; one more is 409 <c>apikey.limit_reached</c>.</summary>
    public const int MaxKeysPerUser = 25;
}

/// <summary><c>POST /users/me/api-keys</c>: <c>name</c> 1 to 64 characters after trim, no control characters.</summary>
public sealed record CreateApiKeyRequest(string? Name);

/// <summary>
/// A not deleted API key of the user. <c>valid</c> false after a raised generation, a disable or a revoked device: such
/// a key can only be deleted. <c>lastUsedAt</c> is the device's <c>LastSeenAt</c> (hour granularity).
/// </summary>
public sealed record ApiKeyView(Guid Id, string Name, Guid DeviceId, DateTimeOffset CreatedAt, DateTimeOffset LastUsedAt, bool Valid);

/// <summary>Answer of <c>POST /users/me/api-keys</c>: the plaintext <c>key</c> appears only here.</summary>
public sealed record ApiKeyCreated(Guid Id, string Name, Guid DeviceId, DateTimeOffset CreatedAt, string Key);

/// <summary>
/// A device of the signed-in user (<c>GET /users/me/devices</c>). <c>current</c> marks the calling device,
/// <c>apiKeyId</c> an API key device.
/// </summary>
public sealed record DeviceView(
    Guid Id,
    string Name,
    string Platform,
    string? AppVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? RevokedAt,
    bool Current,
    Guid? ApiKeyId);

/// <summary>
/// A device in the admin list (<c>GET /devices</c>) with its user. <c>apiKeyDeleted</c> marks the revoked device of a
/// deleted key (listed only with <c>includeRevoked=true</c>).
/// </summary>
public sealed record AdminDeviceView(
    Guid Id,
    Guid UserId,
    string UserName,
    string Name,
    string Platform,
    string? AppVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? RevokedAt,
    Guid? ApiKeyId,
    bool ApiKeyDeleted);

/// <summary>A page of <c>GET /devices</c>, newest <c>lastSeenAt</c> first; <see cref="NextCursor"/> null = last page.</summary>
public sealed record DevicePage(IReadOnlyList<AdminDeviceView> Items, string? NextCursor);
