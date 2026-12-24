namespace Snugshelf.Server.Addons.Downloads;

public enum AddonDownloadTargetKind
{
    /// <summary>A URL the admin entered (URL install, repository index): private addresses allowed.</summary>
    AdminEntered,

    /// <summary>A package URL listed in a repository index: private addresses only on the index host.</summary>
    IndexListed,

    /// <summary>Public addresses only.</summary>
    PublicOnly,
}

/// <summary>
/// Where a download may connect (work package scope item 6). Loopback, link-local, metadata and multicast are refused
/// for every target; this decides only about private addresses.
/// </summary>
public sealed record AddonDownloadTarget
{
    private AddonDownloadTarget(AddonDownloadTargetKind kind, string? indexHost)
    {
        Kind = kind;
        IndexHost = indexHost;
    }

    public AddonDownloadTargetKind Kind { get; }

    /// <summary>The host of the index that listed the URL, only for <see cref="AddonDownloadTargetKind.IndexListed"/>.</summary>
    public string? IndexHost { get; }

    public static AddonDownloadTarget AdminEntered { get; } = new(AddonDownloadTargetKind.AdminEntered, null);

    public static AddonDownloadTarget PublicOnly { get; } = new(AddonDownloadTargetKind.PublicOnly, null);

    /// <summary>A package URL listed by the index at <paramref name="indexUrl"/>.</summary>
    public static AddonDownloadTarget ListedBy(Uri indexUrl)
    {
        ArgumentNullException.ThrowIfNull(indexUrl);
        return new(AddonDownloadTargetKind.IndexListed, HostOf(indexUrl));
    }

    /// <summary>Whether a private address of <paramref name="host"/> may be connected to.</summary>
    public bool AllowsPrivate(string host) => Kind switch
    {
        AddonDownloadTargetKind.AdminEntered => true,
        AddonDownloadTargetKind.IndexListed => string.Equals(host, IndexHost, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>The host of <paramref name="url"/> as compared and resolved: IDN form, IPv6 without brackets.</summary>
    public static string HostOf(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IdnHost.Trim('[', ']');
    }
}
