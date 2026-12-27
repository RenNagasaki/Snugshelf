using Snugshelf.Core.Entities;
using Snugshelf.Server.Addons.Loading;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.FirstParty;

/// <summary>A valid package of the first-party bundle: a zip whose <c>addon.json</c> passes the manifest rules with a <c>snugshelf.*</c> id.</summary>
/// <param name="FileName">The file name in the bundle folder, the notice scope and the audit's source label.</param>
/// <param name="Path">The full path of the package file.</param>
public sealed record FirstPartyPackage(string FileName, string Path, string AddonId, string Version, string ContentDigest);

/// <summary>A bundled file that is skipped (work package scope item 3); <see cref="AddonId"/> is set when its manifest names one.</summary>
public sealed record FirstPartyInvalidFile(string FileName, string? AddonId, string Reason);

/// <summary>
/// What the image ships in <c>addons/first-party/</c> (work package scope item 3): the bundle key, the valid packages in
/// ordinal file name order and the skipped files with their reasons.
/// </summary>
public sealed class FirstPartyBundleContents
{
    public FirstPartyBundleContents(PublisherKey? key, IEnumerable<FirstPartyPackage> packages, IEnumerable<FirstPartyInvalidFile> invalid)
    {
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(invalid);
        Key = key;
        Packages = [.. packages.OrderBy(p => p.FileName, StringComparer.Ordinal)];
        Invalid = [.. invalid.OrderBy(f => f.FileName, StringComparer.Ordinal)];
        if (key is null && Packages.Count > 0)
            throw new ArgumentException("A bundle with packages needs its key.", nameof(key));
    }

    public static FirstPartyBundleContents Empty { get; } = new(null, [], []);

    /// <summary>The public key the server trusts for <c>snugshelf.*</c> (null for an empty bundle).</summary>
    public PublisherKey? Key { get; }

    public IReadOnlyList<FirstPartyPackage> Packages { get; }

    public IReadOnlyList<FirstPartyInvalidFile> Invalid { get; }

    /// <summary>The valid package of <paramref name="addonId"/>, or null.</summary>
    public FirstPartyPackage? Find(string addonId) => Packages.FirstOrDefault(p => string.Equals(p.AddonId, addonId, StringComparison.Ordinal));

    /// <summary>Whether a bundled file names <paramref name="addonId"/>, valid or skipped: such an addon is not retired.</summary>
    public bool Names(string addonId) =>
        Find(addonId) is not null || Invalid.Any(f => string.Equals(f.AddonId, addonId, StringComparison.Ordinal));

    /// <summary>Whether a row of <paramref name="addonId"/> with <paramref name="status"/> is a retired first-party addon:
    /// <c>snugshelf.*</c>, <c>missing</c> and named by no bundled file (its data may be deleted, D175).</summary>
    public bool Retires(string addonId, AddonStatus status) => IsFirstPartyId(addonId) && status == AddonStatus.Missing && !Names(addonId);

    /// <summary>Whether <paramref name="addonId"/> is a first-party id (<c>snugshelf.*</c>, ADDONS.md 4.1).</summary>
    public static bool IsFirstPartyId(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return addonId.StartsWith(AddonManifestParser.ReservedIdPrefix, StringComparison.Ordinal);
    }
}

/// <summary>A bundle the image must not start with (exit code 78): <see cref="File"/> names the key file at fault.</summary>
public sealed class FirstPartyBundleException(string file, string message) : Exception(message)
{
    public string File { get; } = file;
}

/// <summary>
/// The first-party bundle of this start, read once and cached. Throws <see cref="FirstPartyBundleException"/> when the
/// bundle has packages without a key or a key file that does not parse.
/// </summary>
public interface IFirstPartyBundle
{
    Task<FirstPartyBundleContents> ReadAsync(CancellationToken cancellationToken);
}
