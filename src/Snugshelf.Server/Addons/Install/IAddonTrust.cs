using Microsoft.EntityFrameworkCore;
using Snugshelf.Data;
using Snugshelf.Server.Addons.FirstParty;
using Snugshelf.Server.Addons.Packages;

namespace Snugshelf.Server.Addons.Install;

/// <summary>A trusted key of <c>AddonPublisherKeys</c>: <see cref="Key"/> is null when its stored public key does not parse.</summary>
public sealed record AddonPublisherKeyTrust(string Fingerprint, PublisherKey? Key, string? Name);

/// <summary>
/// The keys trusted at one moment (work package scope item 4): for a <c>snugshelf.*</c> id exactly the bundle key, for
/// every other id exactly the rows of <c>AddonPublisherKeys</c> (which may include the bundle key when an admin trusted it).
/// </summary>
public sealed class AddonTrustedKeys
{
    private readonly IReadOnlyList<AddonPublisherKeyTrust> _rows;

    public AddonTrustedKeys(PublisherKey? bundleKey, IEnumerable<AddonPublisherKeyTrust> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        BundleKey = bundleKey;
        _rows = [.. rows];
    }

    public PublisherKey? BundleKey { get; }

    /// <summary>The keys a package or version of <paramref name="addonId"/> may be signed with.</summary>
    public IReadOnlyList<PublisherKey> For(string addonId) =>
        FirstPartyBundleContents.IsFirstPartyId(addonId)
            ? BundleKey is { } bundle ? [bundle] : []
            : [.. _rows.Select(r => r.Key).OfType<PublisherKey>()];

    public bool IsTrusted(string addonId, string fingerprint)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        return FirstPartyBundleContents.IsFirstPartyId(addonId)
            ? string.Equals(BundleKey?.Fingerprint, fingerprint, StringComparison.Ordinal)
            : _rows.Any(r => string.Equals(r.Fingerprint, fingerprint, StringComparison.Ordinal));
    }

    /// <summary>The admin's name of the trusted key; null for the bundle key and for an untrusted one.</summary>
    public string? NameOf(string addonId, string fingerprint) =>
        FirstPartyBundleContents.IsFirstPartyId(addonId)
            ? null
            : _rows.FirstOrDefault(r => string.Equals(r.Fingerprint, fingerprint, StringComparison.Ordinal))?.Name;
}

/// <summary>
/// The one trust source (work package scope item 4) of the installer, the signature check at load, the pending
/// confirmation rule (<see cref="AddonPendingConfirmation"/>) and the admin list.
/// </summary>
public interface IAddonTrust
{
    /// <summary>The keys trusted now: the bundle key of this start and the current rows of <c>AddonPublisherKeys</c>.</summary>
    Task<AddonTrustedKeys> ReadAsync(CancellationToken cancellationToken);
}

public sealed class AddonTrustSource(IDbContextFactory<SnugshelfDbContext> contexts, IFirstPartyBundle bundle) : IAddonTrust
{
    public async Task<AddonTrustedKeys> ReadAsync(CancellationToken cancellationToken)
    {
        var contents = await bundle.ReadAsync(cancellationToken).ConfigureAwait(false);
        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AddonPublisherKeys.AsNoTracking().Select(k => new { k.Fingerprint, k.PublicKey, k.Name })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AddonTrustedKeys(contents.Key,
            rows.Select(r => new AddonPublisherKeyTrust(r.Fingerprint, PublisherKey.TryParse(r.PublicKey, out var key) ? key : null, r.Name)));
    }
}
