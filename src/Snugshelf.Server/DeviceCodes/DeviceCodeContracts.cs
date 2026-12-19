namespace Snugshelf.Server.DeviceCodes;

/// <summary>Fixed values of the device code flow (D138 decision 7, modeled on RFC 8628).</summary>
public static class DeviceCodeRules
{
    public static readonly TimeSpan ExpiresIn = TimeSpan.FromSeconds(600);

    /// <summary>Minimum time between two polls; earlier polls get <c>auth.device_code_slow_down</c>.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Open codes per client partition (<c>NetworkPolicy.PartitionKey</c>).</summary>
    public const int MaxOpenPerPartition = 10;

    /// <summary>Open codes in total (accepted risk, D138).</summary>
    public const int MaxOpenTotal = 1000;

    /// <summary>Crockford Base32 characters of a user code, shown as <c>XXXX-XXXX</c>.</summary>
    public const int UserCodeLength = 8;

    /// <summary>Random bytes of a device code, sent base64url (43 characters).</summary>
    public const int DeviceCodeBytes = 32;

    /// <summary>Platform of a device code start: lowercase <c>[a-z0-9-]</c>, 1 to 40, not <c>api-key</c> or <c>web</c>.</summary>
    public const string PlatformPattern = "^[a-z0-9-]{1,40}$";

    /// <summary>Path of the approval page relative to the WebUI base; <c>?code=XXXX-XXXX</c> in the complete URI.</summary>
    public const string VerificationPath = "/#/link";
}

/// <summary><c>POST /auth/device-code</c>: what the device shows about itself.</summary>
public sealed record DeviceCodeStartRequest(string? DeviceName, string? Platform, string? AppVersion);

/// <summary>
/// Answer of <c>POST /auth/device-code</c>. The device shows <c>userCode</c> and <c>verificationUri</c> (or a QR code
/// of <c>verificationUriComplete</c>) and polls <c>POST /auth/device-code/token</c> every <c>interval</c> seconds until
/// <c>expiresIn</c> seconds have passed.
/// </summary>
public sealed record DeviceCodeStarted(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    string VerificationUriComplete,
    int ExpiresIn,
    int Interval);

/// <summary><c>POST /auth/device-code/token</c>: the device code from the start.</summary>
public sealed record DeviceCodeTokenRequest(string? DeviceCode);

/// <summary><c>POST /auth/device-code/lookup|approve|deny</c>: the user code as typed (case, spaces, hyphens ignored).</summary>
public sealed record UserCodeRequest(string? UserCode);

/// <summary>What the person sees before approving: the device's own statements and the address it started from.</summary>
public sealed record DeviceCodeLookup(
    string DeviceName,
    string Platform,
    string? AppVersion,
    string Ip,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);
