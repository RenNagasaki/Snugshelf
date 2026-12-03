using System.Collections.Concurrent;

namespace Snugshelf.Streaming.LiveTv.Runs;

/// <summary>
/// The timeshift streams of live viewers (plan D-7): at most one per viewer, keyed by viewer id plus <c>rev</c>, never by
/// session. A stream is a <see cref="ChannelRun"/> on a grid whose cell 0 starts at <c>at</c>; it holds no run slot.
/// </summary>
internal sealed class ShiftStreams
{
    private readonly ConcurrentDictionary<Guid, ChannelRun> _streams = new();

    public IReadOnlyCollection<ChannelRun> All => [.. _streams.Values];

    public ChannelRun? Find(Guid viewerId, string rev) =>
        _streams.TryGetValue(viewerId, out var run) && string.Equals(run.Rev, rev, StringComparison.Ordinal) ? run : null;

    /// <summary>Registers <paramref name="run"/> and returns the stream it replaced.</summary>
    public ChannelRun? Replace(Guid viewerId, ChannelRun run)
    {
        ChannelRun? old = null;
        _streams.AddOrUpdate(viewerId, run, (_, existing) =>
        {
            old = existing;
            return run;
        });
        return old;
    }

    public ChannelRun? Remove(Guid viewerId) => _streams.TryRemove(viewerId, out var run) ? run : null;

    public bool Remove(ChannelRun run) => run.ShiftViewer is { } viewer && _streams.TryRemove(new KeyValuePair<Guid, ChannelRun>(viewer, run));
}
