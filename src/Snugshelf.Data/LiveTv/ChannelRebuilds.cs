using Snugshelf.Core.LiveTv;

namespace Snugshelf.Data.LiveTv;

/// <summary>
/// Channel rebuilds requested within one context (<see cref="SnugshelfDbContext.ChannelRebuilds"/>, pattern of
/// <c>db.SessionEndings</c>, D136). Purge participants record here; the caller drains after the commit and hands the
/// requests to <see cref="IChannelScheduleRequests"/>. On a rollback the context is dropped with its records.
/// </summary>
public interface IChannelRebuilds
{
    /// <summary>Records <c>RebuildFrom(at)</c> for the channel; an earlier <paramref name="at"/> wins.</summary>
    void Add(Guid channelId, DateTimeOffset at);

    /// <summary>One <see cref="ChannelScheduleOperation.RebuildFrom"/> request per channel since the last call, then empty.</summary>
    IReadOnlyList<ChannelScheduleRequest> Drain();
}

/// <inheritdoc cref="IChannelRebuilds"/>
public sealed class ChannelRebuilds : IChannelRebuilds
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, DateTimeOffset> _entries = [];

    public void Add(Guid channelId, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(channelId, out var known) || at < known)
                _entries[channelId] = at;
        }
    }

    public IReadOnlyList<ChannelScheduleRequest> Drain()
    {
        lock (_gate)
        {
            var all = _entries.Select(e => new ChannelScheduleRequest(e.Key, ChannelScheduleOperation.RebuildFrom, e.Value)).ToList();
            _entries.Clear();
            return all;
        }
    }
}
