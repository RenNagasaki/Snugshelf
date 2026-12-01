using Snugshelf.Core.LiveTv;

namespace Snugshelf.Core.Events;

/// <summary>What changed in a <see cref="ChannelClientEvent"/>.</summary>
public enum ChannelChange
{
    Updated,
    Programs,
    Removed,
}

/// <summary>
/// Client event <c>channel</c> (LIVE_TV "Job, lock and event", D136). <see cref="Audience"/> is the snapshot after the
/// change (null after a deletion), <see cref="Before"/> the one before it, only for <see cref="ChannelChange.Removed"/>.
/// <c>updated</c> and <c>programs</c> go to whoever passes <see cref="Audience"/>, <c>removed</c> to whoever passes
/// <see cref="Before"/> and not <see cref="Audience"/>. A change that narrows the audience is published as two events.
/// The snapshots never reach the client.
/// </summary>
public sealed record ChannelClientEvent(Guid ChannelId, ChannelChange Change, ChannelAudience? Audience, ChannelAudience? Before = null) : IClientEvent
{
    public string EventType => ClientEventTypes.Channel;

    public object Data => new { type = ClientEventTypes.Channel, channelId = ChannelId, change = Change };
}
