using Snugshelf.Core.Entities;

namespace Snugshelf.Server.Addons.Install;

/// <summary>Where a package came from (ADDONS.md 7.1, 7.2).</summary>
public enum AddonPackageSource
{
    /// <summary>A file in <c>/config/addons/packages/</c>: an unsigned package commits without confirmation and waits.</summary>
    Volume,
    Url,
    Repository,
}

/// <summary>Trust state of a package (D174): signed by a trusted key, or unsigned (none or an unknown key).</summary>
public enum AddonTrust
{
    Signed,
    Unsigned,
}

/// <summary>Which branch of the version rule (ADDONS.md 7.3) a package takes.</summary>
public enum AddonInstallKind
{
    /// <summary>No row: a new addon.</summary>
    New,

    /// <summary>The row's installed folder is missing: the package becomes the installed version.</summary>
    Reinstall,

    /// <summary>A <c>failed</c> row with its folder accepts the same version again.</summary>
    Repair,

    /// <summary>A newer version: it becomes the pending version and loads at the next start.</summary>
    Pending,
}

/// <summary>
/// Whether a row's pending version waits for an admin confirmation (D174): it is unsigned and not confirmed, or signed
/// by a key that is no longer trusted. The one rule of the confirmation, the pre-load, the loader and the admin list.
/// </summary>
public static class AddonPendingConfirmation
{
    public static bool Waits(AddonState row, AddonTrustedKeys trust)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(trust);
        return row.PendingVersion is not null && !row.PendingUnsignedConfirmed
            && (row.PendingPublisherKey is not { } key || !trust.IsTrusted(row.AddonId, key));
    }
}

/// <summary>Input of <see cref="IAddonInstaller.InspectAsync"/>.</summary>
/// <param name="ExpectedSha256">The SHA-256 hex the package must have (repository entry or admin); null for a volume package.</param>
/// <param name="SourceLabel">What the source was (URL, repository name or file name), for the audit and the answer.</param>
/// <param name="ExpectedEntry">The id and version a repository entry lists; a manifest naming others is refused.</param>
public sealed record AddonInspectRequest(string? ExpectedSha256, AddonPackageSource Source, string SourceLabel,
    (string AddonId, string Version)? ExpectedEntry = null)
{
    /// <summary>
    /// A package of the first-party bundle (work package scope items 5 and 6): a <c>snugshelf.*</c> id passes only when
    /// signed by the bundle key, the default package limits apply and the first-party version rule decides; the audit
    /// says <c>source: "firstParty"</c>. Never set from an API request.
    /// </summary>
    internal bool IsFirstParty { get; init; }
}

/// <summary>A staged package and what committing it would do (work package scope item 5).</summary>
/// <param name="Token">32 lowercase hex characters; <see cref="IAddonInstaller.CommitAsync"/> takes it.</param>
/// <param name="Source">The manifest's <c>source</c> (where the code of this version is published).</param>
/// <param name="KeyFingerprint">The key named in <c>signature.json</c>, trusted or not; null when unsigned without one.</param>
/// <param name="KeyName">The trusted key's name, when signed.</param>
/// <param name="InstalledVersion">The row's installed version, null for a new addon.</param>
/// <param name="PendingVersion">The row's pending version, which a pending commit replaces.</param>
/// <param name="ContentDigest">The content digest of the staged files (D174).</param>
public sealed record AddonInspection(
    string Token,
    string AddonId,
    string Version,
    IReadOnlyDictionary<string, string> Names,
    IReadOnlyDictionary<string, string> Descriptions,
    string? Publisher,
    string? License,
    string? Source,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Contributes,
    AddonTrust Trust,
    string? KeyFingerprint,
    string? KeyName,
    string? InstalledVersion,
    string? PendingVersion,
    AddonInstallKind Kind,
    AddonPackageSource PackageSource,
    string SourceLabel,
    string ContentDigest,
    DateTimeOffset ExpiresAt);

/// <summary>A committed package.</summary>
/// <param name="AwaitingConfirmation">Unsigned from the volume: it waits for <see cref="IAddonInstaller.ConfirmAsync"/>.</param>
public sealed record AddonCommitted(string AddonId, string Version, AddonInstallKind Kind, AddonTrust Trust, string? KeyFingerprint,
    bool AwaitingConfirmation);

/// <summary>A confirmed addon: the installed and/or the pending version no longer waits.</summary>
/// <param name="LostFingerprint">The fingerprint the installed version lost (its key is no longer trusted), cleared now.</param>
public sealed record AddonConfirmed(string AddonId, string? InstalledVersion, string? PendingVersion, string? LostFingerprint);

/// <summary>
/// Stages, inspects and commits addon packages from any source (ADDONS.md 7, work package scope items 5 and 7) and
/// confirms unsigned versions.
/// </summary>
public interface IAddonInstaller
{
    /// <summary>
    /// Stages <paramref name="package"/> under <c>/config/addons/.staging/&lt;token&gt;/</c>, checks it and answers the
    /// inspection, valid for 30 minutes. Takes no lock; a refusal leaves no staging folder.
    /// </summary>
    Task<AddonOutcome<AddonInspection>> InspectAsync(Stream package, AddonInspectRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Switches the staged package in under the locks <c>backup</c> and <c>addon-install:{id}</c>, after checking the
    /// digest, the signature against the current trusted keys and the version rule again.
    /// </summary>
    Task<AddonOutcome<AddonCommitted>> CommitAsync(string token, bool confirmUnsigned, Guid? userId, CancellationToken cancellationToken);

    /// <summary>Confirms the waiting installed and/or pending version of <paramref name="addonId"/> as unsigned.</summary>
    Task<AddonOutcome<AddonConfirmed>> ConfirmAsync(string addonId, Guid? userId, CancellationToken cancellationToken);

    /// <summary>Forgets every inspection and empties the staging folder (every start, before the loader).</summary>
    void ExpireStaging();
}

/// <summary>
/// Test seam of the commit: called after every check and before the folders move, so a test can stop an install
/// between extraction and switch, or change the row so its write fails.
/// </summary>
public interface IAddonInstallSeam
{
    Task BeforeSwitchAsync(string addonId, CancellationToken cancellationToken);
}

public sealed class NoAddonInstallSeam : IAddonInstallSeam
{
    public Task BeforeSwitchAsync(string addonId, CancellationToken cancellationToken) => Task.CompletedTask;
}
