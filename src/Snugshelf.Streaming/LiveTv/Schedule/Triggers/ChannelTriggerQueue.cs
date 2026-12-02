namespace Snugshelf.Streaming.LiveTv.Schedule.Triggers;

/// <summary>
/// What the trigger processor takes in one batch: item ids, or after a collapse the libraries of those ids.
/// <see cref="AnyClipLibrary"/> stands for collapsed clip tag changes, whose library the event does not carry.
/// </summary>
public sealed record ChannelTriggerBatch(IReadOnlyCollection<Guid> ItemIds, IReadOnlyCollection<Guid> LibraryIds, bool AnyClipLibrary)
{
    public bool IsEmpty => ItemIds.Count == 0 && LibraryIds.Count == 0 && !AnyClipLibrary;
}

/// <summary>
/// The pending set of changed item ids (in memory, lost on restart: the ticker's first round recomputes every channel).
/// A set, so repeats coalesce; above <see cref="MaxItems"/> ids it collapses to their libraries until the next
/// <see cref="Take"/>.
/// </summary>
public sealed class ChannelTriggerQueue : IDisposable
{
    public const int MaxItems = 10_000;

    private readonly Lock _sync = new();
    private readonly SemaphoreSlim _signal = new(0, 1);
    private Dictionary<Guid, Guid?> _items = [];
    private HashSet<Guid> _libraries = [];
    private bool _anyClipLibrary;
    private bool _collapsed;

    /// <summary>Adds changed items; <paramref name="libraryId"/> is null when the event does not name it (clip tags).</summary>
    public void Add(Guid? libraryId, IEnumerable<Guid> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var added = false;
        lock (_sync)
        {
            foreach (var id in itemIds)
            {
                added = true;
                if (_collapsed)
                    AddLibrary(libraryId);
                else
                    _items[id] = libraryId;
            }
            if (!_collapsed && _items.Count > MaxItems)
            {
                foreach (var library in _items.Values)
                    AddLibrary(library);
                _items = [];
                _collapsed = true;
            }
        }
        if (added && _signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
                // Another producer signalled first; one pending signal is enough.
            }
        }
    }

    /// <summary>Takes everything pending and starts a new set.</summary>
    public ChannelTriggerBatch Take()
    {
        lock (_sync)
        {
            var batch = new ChannelTriggerBatch([.. _items.Keys], [.. _libraries], _anyClipLibrary);
            _items = [];
            _libraries = [];
            _anyClipLibrary = false;
            _collapsed = false;
            return batch;
        }
    }

    /// <summary>Completes when something was added since the last wait.</summary>
    public Task WaitAsync(CancellationToken cancellationToken) => _signal.WaitAsync(cancellationToken);

    public void Dispose() => _signal.Dispose();

    private void AddLibrary(Guid? libraryId)
    {
        if (libraryId is { } library)
            _libraries.Add(library);
        else
            _anyClipLibrary = true;
    }
}
