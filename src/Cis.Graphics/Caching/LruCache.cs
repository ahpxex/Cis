namespace Cis.Graphics;

/// <summary>
/// A least-recently-used cache bounded by the total cost of its entries (typically bytes), used by renderers for
/// uploaded textures and other resources that are expensive to recreate but must not grow without limit.
/// </summary>
/// <remarks>Not thread-safe: a cache belongs to the renderer that owns the resources.</remarks>
public sealed class LruCache<TKey, TValue>
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _map = [];
    private readonly LinkedList<Entry> _order = [];
    private readonly Action<TKey, TValue>? _evicted;

    /// <param name="budget">Maximum total cost of the entries.</param>
    /// <param name="evicted">Called for every entry that leaves the cache (eviction, removal or clear), to free it.</param>
    public LruCache(long budget, Action<TKey, TValue>? evicted = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        Budget = budget;
        _evicted = evicted;
    }

    public long Budget { get; }
    public long TotalCost { get; private set; }
    public int Count => _map.Count;

    /// <summary>Looks up <paramref name="key"/> and marks it as most recently used.</summary>
    public bool TryGet(TKey key, out TValue value)
    {
        if (!_map.TryGetValue(key, out var node))
        {
            value = default!;
            return false;
        }
        _order.Remove(node);
        _order.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    /// <summary>
    /// Adds or replaces an entry, evicting least recently used entries until the total cost fits the budget.
    /// </summary>
    /// <returns>False if <paramref name="cost"/> alone exceeds the budget; the entry is not added.</returns>
    public bool Add(TKey key, TValue value, long cost)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cost);
        if (cost > Budget) return false;
        Remove(key);
        while (TotalCost + cost > Budget) Evict(_order.Last!);
        _map[key] = _order.AddFirst(new Entry(key, value, cost));
        TotalCost += cost;
        return true;
    }

    /// <summary>The entry used least recently, without marking it used; false when the cache is empty.</summary>
    public bool TryPeekLeastRecent(out TKey key, out TValue value)
    {
        if (_order.Last is not { } last)
        {
            key = default!;
            value = default!;
            return false;
        }
        (key, value) = (last.Value.Key, last.Value.Value);
        return true;
    }

    public bool Remove(TKey key)
    {
        if (!_map.TryGetValue(key, out var node)) return false;
        Evict(node);
        return true;
    }

    /// <summary>Removes every entry, e.g. when the device that owns the resources is lost.</summary>
    public void Clear()
    {
        while (_order.Last is { } last) Evict(last);
    }

    private void Evict(LinkedListNode<Entry> node)
    {
        _order.Remove(node);
        _map.Remove(node.Value.Key);
        TotalCost -= node.Value.Cost;
        _evicted?.Invoke(node.Value.Key, node.Value.Value);
    }

    private readonly record struct Entry(TKey Key, TValue Value, long Cost);
}
