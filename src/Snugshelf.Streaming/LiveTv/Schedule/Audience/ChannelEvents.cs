using Snugshelf.Core.Events;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Schedule.Audience;

/// <summary>
/// The client event <c>channel</c> (LIVE_TV "Job, lock and event", D136), published after the commit. A change of the
/// audience in any field is published as <c>updated</c> plus <c>removed</c> with the snapshot before, so a narrowing
/// reaches the users who lost the channel (<c>EventVisibility</c> sends <c>removed</c> only to them).
/// </summary>
public sealed class ChannelEvents(IEventBus bus)
{
    public void Updated(Guid channelId, ChannelAudience before, ChannelAudience after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        bus.Publish(new ChannelClientEvent(channelId, ChannelChange.Updated, after));
        if (!SameAudience(before, after))
            bus.Publish(new ChannelClientEvent(channelId, ChannelChange.Removed, after, before));
    }

    public void Programs(Guid channelId, ChannelAudience after)
    {
        ArgumentNullException.ThrowIfNull(after);
        bus.Publish(new ChannelClientEvent(channelId, ChannelChange.Programs, after));
    }

    public void Removed(Guid channelId, ChannelAudience before)
    {
        ArgumentNullException.ThrowIfNull(before);
        bus.Publish(new ChannelClientEvent(channelId, ChannelChange.Removed, null, before));
    }

    /// <summary>Field by field, the sets by content (record equality would compare the set references).</summary>
    public static bool SameAudience(ChannelAudience a, ChannelAudience b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.OwnerUserId == b.OwnerUserId
            && a.Visibility == b.Visibility
            && a.AgeRating == b.AgeRating
            && a.HasUnrated == b.HasUnrated
            && a.RatingStale == b.RatingStale
            && a.MemberIds.SetEquals(b.MemberIds)
            && a.LibraryIds.SetEquals(b.LibraryIds);
    }
}
