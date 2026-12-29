using Snugshelf.Addons.Abstractions.Store;
using MuteMap = System.Collections.Generic.Dictionary<string, System.DateTimeOffset>;

namespace Snugshelf.Addons.YouTube;

/// <summary>The channels whose bell a user switched off (row <c>mutes</c>).</summary>
internal sealed class YouTubeMuteStore(IAddonStore store, YouTubeLinkedWrites writes, TimeProvider time)
{
    public async Task<IReadOnlySet<string>> GetAsync(Guid userId, CancellationToken cancellationToken) =>
        (await ReadAsync(userId, cancellationToken).ConfigureAwait(false)).Keys.ToHashSet(StringComparer.Ordinal);

    /// <summary>Switches one bell; a channel already muted keeps its time.</summary>
    public Task<YouTubeWrite> SetAsync(Guid userId, Guid linkId, string channelId, bool muted, CancellationToken cancellationToken)
    {
        var now = YouTubeRows.Now(time);
        return writes.RunAsync(userId, linkId, (transaction, stop) => ChangeAsync(transaction.Store, userId,
            mutes => muted ? mutes.TryAdd(channelId, now) : mutes.Remove(channelId), stop), cancellationToken);
    }

    /// <summary>
    /// Removes the mutes of channels missing in <paramref name="subscribed"/>. <paramref name="readAt"/> is the time before the
    /// subscriptions were asked for: a mute set since then may be of a channel the list does not know yet and stays.
    /// </summary>
    public async Task<YouTubeWrite> PruneAsync(Guid userId, Guid linkId, IReadOnlySet<string> subscribed, DateTimeOffset readAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscribed);
        var before = YouTubeRows.Truncate(readAt);
        if (Stale(await ReadAsync(userId, cancellationToken).ConfigureAwait(false)).Count == 0)
            return YouTubeWrite.Done;
        return await writes.RunAsync(userId, linkId, (transaction, stop) => ChangeAsync(transaction.Store, userId, mutes =>
        {
            var stale = Stale(mutes);
            stale.ForEach(channel => mutes.Remove(channel));
            return stale.Count > 0;
        }, stop), cancellationToken).ConfigureAwait(false);

        List<string> Stale(MuteMap mutes) => [.. mutes.Where(m => !subscribed.Contains(m.Key) && m.Value < before).Select(m => m.Key)];
    }

    /// <summary>Removes every mute of the link on a store bound to the caller's transaction (retention) and returns their number.</summary>
    public async Task<int> ClearAsync(IAddonStore bound, Guid userId, Guid linkId, CancellationToken cancellationToken)
    {
        var target = AddonStoreTarget.User(userId);
        if (await YouTubeRows.ReadAsync<MuteMap>(bound, target, YouTubeStoreKeys.Mutes, cancellationToken).ConfigureAwait(false) is null)
            return 0;
        var removed = 0;
        var outcome = await writes.RunBoundAsync(bound, userId, linkId, () => YouTubeRows.ChangeAsync<MuteMap>(bound, target, YouTubeStoreKeys.Mutes, mutes =>
        {
            removed = mutes?.Count ?? 0;
            return YouTubeChange<MuteMap>.Delete;
        }, cancellationToken), cancellationToken).ConfigureAwait(false);
        return outcome == YouTubeWrite.Done ? removed : 0;
    }

    private async Task<MuteMap> ReadAsync(Guid userId, CancellationToken cancellationToken) =>
        await YouTubeRows.ReadAsync<MuteMap>(store, AddonStoreTarget.User(userId), YouTubeStoreKeys.Mutes, cancellationToken).ConfigureAwait(false) ?? [];

    private static Task<YouTubeWrite> ChangeAsync(IAddonStore bound, Guid userId, Func<MuteMap, bool> change, CancellationToken cancellationToken) =>
        YouTubeRows.ChangeAsync<MuteMap>(bound, AddonStoreTarget.User(userId), YouTubeStoreKeys.Mutes, stored =>
        {
            var mutes = stored ?? [];
            if (!change(mutes))
                return YouTubeChange<MuteMap>.Keep;
            return mutes.Count == 0 ? YouTubeChange<MuteMap>.Delete : YouTubeChange<MuteMap>.Write(mutes);
        }, cancellationToken);
}
