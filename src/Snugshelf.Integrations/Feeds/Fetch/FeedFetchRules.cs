namespace Snugshelf.Integrations.Feeds.Fetch;

/// <summary>
/// The rules of the feed fetch and the feed retention without I/O (decisions 8, 15 and 22 of plan <c>m8-ext-import-feeds</c>):
/// the date clamp, the unavailable marking of a fetch result, the notification window and the retention cut-offs.
/// </summary>
public static class FeedFetchRules
{
    /// <summary>A publication time later than the fetch time by more than this is clamped to the fetch time.</summary>
    public static readonly TimeSpan FutureTolerance = TimeSpan.FromDays(1);

    /// <summary>A new entry notifies only when it was published within this window before the fetch.</summary>
    public static readonly TimeSpan NotifyWindow = TimeSpan.FromDays(7);

    /// <summary>An unfollowed source, and an entry unavailable this long, goes in the housekeeping step <c>feed-retention</c>.</summary>
    public static readonly TimeSpan RetentionAge = TimeSpan.FromDays(30);

    /// <summary>The newest entries per source (by <c>PublishedAt</c>, then id) that stay; older ones go (decision 22).</summary>
    public const int MaxEntriesPerSource = 1000;

    /// <summary>The stored publication time: UTC, clamped to <paramref name="fetchedAt"/> when more than one day after it.</summary>
    public static DateTimeOffset StoredPublishedAt(DateTimeOffset publishedAt, DateTimeOffset fetchedAt) =>
        publishedAt - fetchedAt > FutureTolerance ? fetchedAt.ToUniversalTime() : publishedAt.ToUniversalTime();

    /// <summary>
    /// Which stored entries a fetch result marks unavailable and which it makes available again: an entry the result lists
    /// is available; with a <paramref name="complete"/> result every available stored entry it does not list becomes
    /// unavailable, an incremental result marks nothing.
    /// </summary>
    public static (IReadOnlyList<Guid> Mark, IReadOnlyList<Guid> Clear) Availability(IReadOnlyCollection<StoredFeedEntry> stored,
        IReadOnlySet<string> listed, bool complete)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(listed);
        var clear = stored.Where(e => e.Unavailable && listed.Contains(e.ExternalId)).Select(e => e.Id).ToList();
        var mark = complete ? stored.Where(e => !e.Unavailable && !listed.Contains(e.ExternalId)).Select(e => e.Id).ToList() : [];
        return (mark, clear);
    }

    /// <summary>
    /// Whether a new entry notifies a follower: published after the follow was created and within <see cref="NotifyWindow"/>
    /// before <paramref name="now"/>, and not unavailable.
    /// </summary>
    public static bool Notifies(DateTimeOffset publishedAt, DateTimeOffset followCreatedAt, DateTimeOffset now, bool unavailable) =>
        !unavailable && publishedAt > followCreatedAt && publishedAt > now - NotifyWindow;

    /// <summary>The time before which an unfollowed source or an unavailable entry is old enough to go.</summary>
    public static DateTimeOffset RetentionCutoff(DateTimeOffset now) => now - RetentionAge;

    /// <summary>
    /// The smallest GUIDv7 created at the millisecond of <paramref name="at"/>: a GUIDv7 id sorts below it exactly when it was
    /// created before that millisecond (the id of a source never fetched stands for its creation time).
    /// </summary>
    public static Guid FirstVersion7At(DateTimeOffset at)
    {
        var milliseconds = at.ToUnixTimeMilliseconds();
        Span<byte> bytes = stackalloc byte[16];
        for (var i = 5; i >= 0; i--)
        {
            bytes[i] = (byte)(milliseconds & 0xFF);
            milliseconds >>= 8;
        }
        bytes[6] = 0x70;
        bytes[8] = 0x80;
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>What the fetch knows of a stored entry of the fetched source.</summary>
public sealed record StoredFeedEntry(Guid Id, string ExternalId, bool Unavailable);
