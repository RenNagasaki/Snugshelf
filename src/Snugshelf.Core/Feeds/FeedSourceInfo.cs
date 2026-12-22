namespace Snugshelf.Core.Feeds;

/// <summary>
/// A registered feed source as Core sees it (decision 12 of plan <c>m8-ext-import-feeds</c>): the owning addon (at most one
/// feed source per addon, so the addon id names it; it is <c>FeedSource.AddonId</c> and <c>FeedEntryState.SourceKind</c>),
/// its registered name and the library types it serves, read once at load.
/// </summary>
public sealed record FeedSourceInfo(string AddonId, string Name, IReadOnlyList<string> LibraryTypes)
{
    public bool Serves(string libraryType) => LibraryTypes.Contains(libraryType, StringComparer.Ordinal);
}

/// <summary>
/// Which addons serve their feed source at one moment (ADDONS.md 9.2): loaded in this start, enabled now and listing
/// <c>feedSources</c> in <c>contributes</c>. Take one per request, job run or view build and pass it on.
/// </summary>
public sealed class FeedSourceSnapshot(IReadOnlySet<string> feedSourceAddons)
{
    public static FeedSourceSnapshot None { get; } = new(new HashSet<string>(StringComparer.Ordinal));

    /// <summary>Whether the addon <paramref name="addonId"/> serves its feed source now.</summary>
    public bool IsAddonAvailable(string addonId)
    {
        ArgumentNullException.ThrowIfNull(addonId);
        return feedSourceAddons.Contains(addonId);
    }
}

/// <summary>Takes a <see cref="FeedSourceSnapshot"/> (the host: <c>IAddonAvailability</c> for <c>feedSources</c>).</summary>
public interface IFeedSourceSnapshots
{
    Task<FeedSourceSnapshot> TakeAsync(CancellationToken cancellationToken);
}
