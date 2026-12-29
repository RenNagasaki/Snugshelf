using Microsoft.Extensions.Logging;
using Snugshelf.Addons.Abstractions.Store;
using SeenMap = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, System.DateTimeOffset>>;

namespace Snugshelf.Addons.YouTube;

/// <summary>A video listed in the feed of a channel.</summary>
internal sealed record YouTubeSighting(string ChannelId, string VideoId);

/// <summary>
/// Outcome of <see cref="YouTubeSeenStore.RecordAsync"/>; <see cref="Added"/> holds the ids of the videos seen for the first
/// time, none unless <see cref="Status"/> is <see cref="YouTubeWrite.Done"/>.
/// </summary>
internal sealed record YouTubeSeenResult(YouTubeWrite Status, IReadOnlySet<string> Added);

/// <summary>
/// The videos a user's feeds have shown (rows <c>seen/0</c> to <c>seen/f</c>). A row is written only for a new video or a
/// stored sighting at least <see cref="RefreshAfter"/> old; before that entries over <see cref="MaxAge"/> go, then the oldest
/// until the row fits.
/// </summary>
internal sealed partial class YouTubeSeenStore(IAddonStore store, YouTubeLinkedWrites writes, TimeProvider time, ILogger<YouTubeSeenStore> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    public static readonly TimeSpan RefreshAfter = TimeSpan.FromDays(1);

    /// <summary>Channel id to video id to the last stored sighting.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, DateTimeOffset>>> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        (await RowsAsync(store, userId, cancellationToken).ConfigureAwait(false)).Values.SelectMany(row => row)
            .ToDictionary(c => c.Key, c => (IReadOnlyDictionary<string, DateTimeOffset>)c.Value, StringComparer.Ordinal);

    /// <summary>
    /// Records the sightings of one run in one transaction: all of them or, with another status than
    /// <see cref="YouTubeWrite.Done"/>, none. Without news no transaction is opened.
    /// </summary>
    public async Task<YouTubeSeenResult> RecordAsync(Guid userId, Guid linkId, IReadOnlyCollection<YouTubeSighting> sightings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sightings);
        var now = YouTubeRows.Now(time);
        var stored = await RowsAsync(store, userId, cancellationToken).ConfigureAwait(false);
        var news = sightings.GroupBy(s => YouTubeStoreKeys.Seen(s.ChannelId), StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Where(row => Merge(stored.GetValueOrDefault(row.Key), row, now).Changed).ToList();
        var added = new HashSet<string>(StringComparer.Ordinal);
        if (news.Count == 0)
            return new YouTubeSeenResult(YouTubeWrite.Done, added);

        var dropped = 0;
        var status = await writes.RunAsync(userId, linkId, async (transaction, stop) =>
        {
            foreach (var row in news)
            {
                IReadOnlyList<string> addedHere = [];
                var droppedHere = 0;
                var outcome = await YouTubeRows.ChangeAsync<SeenMap>(transaction.Store, AddonStoreTarget.User(userId), row.Key, map =>
                {
                    var merged = Merge(map, row, now);
                    addedHere = merged.Added;
                    if (!merged.Changed)
                        return YouTubeChange<SeenMap>.Keep;
                    RemoveBefore(merged.Map, now - MaxAge);
                    (var fitting, droppedHere) = Fit(merged.Map);
                    return YouTubeChange<SeenMap>.Write(fitting);
                }, stop).ConfigureAwait(false);
                if (outcome != YouTubeWrite.Done)
                    return outcome;
                added.UnionWith(addedHere);
                dropped += droppedHere;
            }
            return YouTubeWrite.Done;
        }, cancellationToken).ConfigureAwait(false);
        if (status != YouTubeWrite.Done)
            return new YouTubeSeenResult(status, new HashSet<string>());
        if (dropped > 0)
            LogDropped(logger, dropped);
        return new YouTubeSeenResult(status, added);
    }

    /// <summary>
    /// Removes the link's sightings before <paramref name="before"/> on a store bound to the caller's transaction (retention) and
    /// returns their number.
    /// </summary>
    public async Task<int> PruneAsync(IAddonStore bound, Guid userId, Guid linkId, DateTimeOffset before, CancellationToken cancellationToken)
    {
        var rows = await RowsAsync(bound, userId, cancellationToken).ConfigureAwait(false);
        string[] old = [.. rows.Where(row => row.Value.Values.Any(videos => videos.Values.Any(at => at < before))).Select(row => row.Key)];
        if (old.Length == 0)
            return 0;
        var total = 0;
        await writes.RunBoundAsync(bound, userId, linkId, async () =>
        {
            total = await PruneRowsAsync(bound, AddonStoreTarget.User(userId), old, before, cancellationToken).ConfigureAwait(false);
            return YouTubeWrite.Done;
        }, cancellationToken).ConfigureAwait(false);
        return total;
    }

    private static async Task<int> PruneRowsAsync(IAddonStore bound, AddonStoreTarget target, IEnumerable<string> keys, DateTimeOffset before,
        CancellationToken cancellationToken)
    {
        var total = 0;
        foreach (var key in keys)
        {
            var removed = 0;
            var outcome = await YouTubeRows.ChangeAsync<SeenMap>(bound, target, key, map =>
            {
                removed = map is null ? 0 : RemoveBefore(map, before);
                if (removed == 0)
                    return YouTubeChange<SeenMap>.Keep;
                return map!.Count == 0 ? YouTubeChange<SeenMap>.Delete : YouTubeChange<SeenMap>.Write(map);
            }, cancellationToken).ConfigureAwait(false);
            if (outcome == YouTubeWrite.Done)
                total += removed;
        }
        return total;
    }

    private static async Task<Dictionary<string, SeenMap>> RowsAsync(IAddonStore source, Guid userId, CancellationToken cancellationToken)
    {
        var page = await source.ListAsync(AddonStoreTarget.User(userId), YouTubeStoreKeys.SeenPrefix, null, YouTubeStoreKeys.AllSeen.Count, cancellationToken)
            .ConfigureAwait(false);
        return page.Entries.ToDictionary(e => e.Key, YouTubeRows.Parse<SeenMap>, StringComparer.Ordinal);
    }

    private static (SeenMap Map, IReadOnlyList<string> Added, bool Changed) Merge(SeenMap? stored, IEnumerable<YouTubeSighting> sightings, DateTimeOffset now)
    {
        var map = stored ?? [];
        var added = new List<string>();
        var refreshed = false;
        foreach (var (channelId, videoId) in sightings)
        {
            if (!map.TryGetValue(channelId, out var videos))
                map[channelId] = videos = [];
            if (videos.TryAdd(videoId, now))
            {
                added.Add(videoId);
            }
            else if (now - videos[videoId] >= RefreshAfter)
            {
                videos[videoId] = now;
                refreshed = true;
            }
        }
        return (map, added, refreshed || added.Count > 0);
    }

    private static int RemoveBefore(SeenMap map, DateTimeOffset before)
    {
        var removed = 0;
        foreach (var (channelId, videos) in map.ToList())
        {
            foreach (var (videoId, _) in videos.Where(v => v.Value < before).ToList())
            {
                videos.Remove(videoId);
                removed++;
            }
            if (videos.Count == 0)
                map.Remove(channelId);
        }
        return removed;
    }

    private static (SeenMap Map, int Dropped) Fit(SeenMap map)
    {
        if (Fits(map))
            return (map, 0);
        var newestFirst = map.SelectMany(c => c.Value.Select(v => (Channel: c.Key, Video: v.Key, At: v.Value)))
            .OrderByDescending(v => v.At).ThenBy(v => v.Video, StringComparer.Ordinal).ToList();
        var (fits, exceeds) = (0, newestFirst.Count);
        while (exceeds - fits > 1)
        {
            var middle = fits + ((exceeds - fits) / 2);
            if (Fits(Newest(middle)))
                fits = middle;
            else
                exceeds = middle;
        }
        return (Newest(fits), newestFirst.Count - fits);

        SeenMap Newest(int count) => newestFirst.Take(count).GroupBy(v => v.Channel, StringComparer.Ordinal)
            .ToDictionary(c => c.Key, c => c.ToDictionary(v => v.Video, v => v.At, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static bool Fits(SeenMap map) => YouTubeRows.SizeInBytes(map) <= IAddonStore.MaxValueBytes;

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} of the oldest seen YouTube videos of a user were left out, their store row would be too large")]
    private static partial void LogDropped(ILogger logger, int count);
}
