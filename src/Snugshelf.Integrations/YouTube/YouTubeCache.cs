namespace Snugshelf.Integrations.YouTube;

/// <summary>
/// A bounded in-memory cache (D164 (3)): entries carry the time they were stored, a reader passes the age it accepts,
/// and the least recently used entry goes when <see cref="Capacity"/> is reached. Thread-safe; clocks through
/// <see cref="TimeProvider"/>.
/// </summary>
public sealed class YouTubeCache<TKey, TValue>(int capacity, TimeProvider time)
    where TKey : notnull
{
    private sealed class Node(TKey key, TValue value, DateTimeOffset storedAt)
    {
        public TKey Key { get; } = key;

        public TValue Value { get; set; } = value;

        public DateTimeOffset StoredAt { get; set; } = storedAt;
    }

    private readonly Dictionary<TKey, LinkedListNode<Node>> _entries = [];
    private readonly LinkedList<Node> _order = new();
    private readonly Lock _gate = new();

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public int Count
    {
        get
        {
            lock (_gate)
                return _entries.Count;
        }
    }

    /// <summary>The value when it was stored less than <paramref name="maxAge"/> ago.</summary>
    public bool TryGet(TKey key, TimeSpan maxAge, out TValue value) => TryGet(key, maxAge, out value, out _);

    public bool TryGet(TKey key, TimeSpan maxAge, out TValue value, out DateTimeOffset storedAt)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node) && now - node.Value.StoredAt < maxAge)
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                storedAt = node.Value.StoredAt;
                return true;
            }
        }
        value = default!;
        storedAt = default;
        return false;
    }

    public void Set(TKey key, TValue value) => Set(key, value, time.GetUtcNow());

    public void Set(TKey key, TValue value, DateTimeOffset storedAt)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                existing.Value.Value = value;
                existing.Value.StoredAt = storedAt;
                _order.Remove(existing);
                _order.AddFirst(existing);
                return;
            }
            if (_entries.Count >= Capacity && _order.Last is { } oldest)
            {
                _order.RemoveLast();
                _entries.Remove(oldest.Value.Key);
            }
            _entries[key] = _order.AddFirst(new Node(key, value, storedAt));
        }
    }

    /// <summary>Marks the entry as stored now without changing its value (a <c>304</c>).</summary>
    public void Touch(TKey key)
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node))
                node.Value.StoredAt = now;
        }
    }

    public void Remove(TKey key)
    {
        lock (_gate)
        {
            if (_entries.Remove(key, out var node))
                _order.Remove(node);
        }
    }

    public void RemoveWhere(Func<TKey, bool> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        lock (_gate)
        {
            foreach (var key in _entries.Keys.Where(match).ToList())
            {
                _order.Remove(_entries[key]);
                _entries.Remove(key);
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
        }
    }
}
