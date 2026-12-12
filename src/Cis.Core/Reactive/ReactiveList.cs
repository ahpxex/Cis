using System.Collections;

namespace Cis.Reactive;

/// <summary>What one change to a <see cref="ReactiveList{T}"/> did.</summary>
public enum ListChangeKind : byte
{
    /// <summary><see cref="ListChange.Count"/> items were inserted at <see cref="ListChange.Index"/>.</summary>
    Inserted,

    /// <summary><see cref="ListChange.Count"/> items were removed from <see cref="ListChange.Index"/> on.</summary>
    Removed,

    /// <summary>The item at <see cref="ListChange.Index"/> moved to <see cref="ListChange.To"/> (an index in the list after the move).</summary>
    Moved,

    /// <summary>The <see cref="ListChange.Count"/> items from <see cref="ListChange.Index"/> on were each replaced by another.</summary>
    Replaced,

    /// <summary>Everything may have changed: the list holds other items, as many as it now does.</summary>
    Reset,
}

/// <summary>One change to a <see cref="ReactiveList{T}"/>, told to what follows it change by change.</summary>
/// <param name="Kind">What the change did.</param>
/// <param name="Index">Where it happened: the first index inserted, removed or replaced, or the index moved from.</param>
/// <param name="Count">How many items it inserted, removed or replaced: one for a move, the new count for a reset.</param>
/// <param name="To">For a move, the index the item moved to; otherwise <paramref name="Index"/>.</param>
public readonly record struct ListChange(ListChangeKind Kind, int Index, int Count, int To);

/// <summary>
/// A list whose readers follow it: what reads <see cref="Count"/> is told when items come or go, what reads its items
/// (the indexer, a <c>foreach</c>) when any of them changes, as a signal tells; and what follows it change by change
/// (<see cref="Follow"/>: a <c>For</c>, a <c>VirtualList</c>) learns exactly which items came, went, moved or were
/// replaced, so it builds, moves and disposes only what those touched.
/// </summary>
/// <remarks>
/// <para>
/// For a list the app changes item by item: one added, one removed, one moved. A list worked out from others (the
/// items matching a search, grouped by day) stays a <see cref="Computed{T}"/> read with keys: it changes as a whole
/// whenever what it reads does, and nothing would be saved by telling it change by change.
/// </para>
/// <para>
/// Like a signal, it belongs to the thread that made it, a write that changes nothing (an item set to one equal to it)
/// tells no one, and the changes made in a <see cref="Reactive.Batch(Action)"/> run what follows them once. Each change
/// is still told to those following change by change as it is made, in order. Changing it costs nothing more than the
/// list it wraps while nothing follows it: no change is recorded, nothing is allocated.
/// </para>
/// <para>
/// Reading <see cref="Count"/>, the items or enumerating it subscribes the running computation, as reading a signal's
/// <c>Value</c> does: where a block is built, that reads once. <see cref="Peek"/> reads without subscribing.
/// </para>
/// </remarks>
public sealed class ReactiveList<T> : IReadOnlyList<T>
{
    private readonly List<T> _items;
    private readonly IEqualityComparer<T> _comparer;
    // What reads the count, and what reads the items: an item replaced changes the second only.
    private readonly ListNode _count = new();
    private readonly ListNode _contents = new();
    private Action<ListChange>[] _followers = [];
    private int _followerCount;
    private bool _telling;
    private UntrackedView? _view;

    public ReactiveList(IEqualityComparer<T>? comparer = null)
    {
        _items = [];
        _comparer = comparer ?? EqualityComparer<T>.Default;
    }

    public ReactiveList(IEnumerable<T> items, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
        _comparer = comparer ?? EqualityComparer<T>.Default;
    }

    /// <summary>How many items it holds; what reads it is told when items come or go.</summary>
    public int Count
    {
        get
        {
            _count.VerifyAccess();
            ReactiveRuntime.Current.Track(_count);
            return _items.Count;
        }
    }

    /// <summary>
    /// The item at <paramref name="index"/>; what reads it is told when the items change. Set, it replaces the item,
    /// telling no one when the new one is equal to it.
    /// </summary>
    public T this[int index]
    {
        get
        {
            _contents.VerifyAccess();
            ReactiveRuntime.Current.Track(_contents);
            return _items[index];
        }
        set
        {
            Verify();
            if (_comparer.Equals(_items[index], value)) return;
            _items[index] = value;
            Changed(new ListChange(ListChangeKind.Replaced, index, 1, index), countChanged: false);
        }
    }

    /// <summary>The items as they are, read without subscribing the running computation (as a signal's <c>Peek</c>).</summary>
    public IReadOnlyList<T> Peek()
    {
        _contents.VerifyAccess();
        return _view ??= new UntrackedView(_items);
    }

    /// <summary>Enumerates the items, subscribing the running computation to them. Changing the list meanwhile throws.</summary>
    public List<T>.Enumerator GetEnumerator()
    {
        _contents.VerifyAccess();
        ReactiveRuntime.Current.Track(_contents);
        return _items.GetEnumerator();
    }

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The index of the first item equal to <paramref name="item"/>, or -1; subscribes to the items.</summary>
    public int IndexOf(T item)
    {
        _contents.VerifyAccess();
        ReactiveRuntime.Current.Track(_contents);
        return IndexOfUntracked(item);
    }

    /// <summary>Whether an item equal to <paramref name="item"/> is in it; subscribes to the items.</summary>
    public bool Contains(T item) => IndexOf(item) >= 0;

    public void Add(T item) => Insert(_items.Count, item);

    public void Insert(int index, T item)
    {
        Verify();
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)_items.Count, nameof(index));
        _items.Insert(index, item);
        Changed(new ListChange(ListChangeKind.Inserted, index, 1, index), countChanged: true);
    }

    public void AddRange(IEnumerable<T> items) => InsertRange(_items.Count, items);

    /// <summary>Inserts <paramref name="items"/> at <paramref name="index"/>, as one change; none tells no one.</summary>
    public void InsertRange(int index, IEnumerable<T> items)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)index, (uint)_items.Count, nameof(index));
        var before = _items.Count;
        _items.InsertRange(index, items);
        var added = _items.Count - before;
        if (added > 0) Changed(new ListChange(ListChangeKind.Inserted, index, added, index), countChanged: true);
    }

    public void RemoveAt(int index) => RemoveRange(index, 1);

    /// <summary>Removes <paramref name="count"/> items from <paramref name="index"/> on, as one change; none tells no one.</summary>
    public void RemoveRange(int index, int count)
    {
        Verify();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index + count, _items.Count, nameof(count));
        if (count == 0) return;
        _items.RemoveRange(index, count);
        Changed(new ListChange(ListChangeKind.Removed, index, count, index), countChanged: true);
    }

    /// <summary>Removes the first item equal to <paramref name="item"/>; returns whether there was one.</summary>
    public bool Remove(T item)
    {
        Verify();
        var index = IndexOfUntracked(item);
        if (index < 0) return false;
        RemoveRange(index, 1);
        return true;
    }

    /// <summary>
    /// Removes every item <paramref name="match"/> holds for; returns how many. Each run of neighbors removed is one
    /// change, the last run first, so a follower's indices stay those of the items before it.
    /// </summary>
    public int RemoveAll(Predicate<T> match)
    {
        ArgumentNullException.ThrowIfNull(match);
        Verify();
        var removed = 0;
        // Matched before anything is removed: the predicate may read the list.
        var end = _items.Count;
        var matches = end <= 256 ? stackalloc bool[end] : new bool[end];
        for (var i = 0; i < end; i++) matches[i] = match(_items[i]);
        var runtime = ReactiveRuntime.Current;
        runtime.BatchDepth++;
        try
        {
            for (var i = end - 1; i >= 0;)
            {
                if (!matches[i])
                {
                    i--;
                    continue;
                }
                var last = i;
                while (i >= 0 && matches[i]) i--;
                RemoveRange(i + 1, last - i);
                removed += last - i;
            }
        }
        finally
        {
            runtime.BatchDepth--;
        }
        if (removed > 0) runtime.FlushIfIdle();
        return removed;
    }

    /// <summary>
    /// Moves the item at <paramref name="from"/> to <paramref name="to"/>, an index in the list after the move (as
    /// removing it and inserting it there would); to where it is tells no one.
    /// </summary>
    public void Move(int from, int to)
    {
        Verify();
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)from, (uint)_items.Count, nameof(from));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)to, (uint)_items.Count, nameof(to));
        if (from == to) return;
        var item = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, item);
        Changed(new ListChange(ListChangeKind.Moved, from, 1, to), countChanged: false);
    }

    /// <summary>Removes every item; an empty list tells no one.</summary>
    public void Clear()
    {
        Verify();
        RemoveRange(0, _items.Count);
    }

    /// <summary>
    /// Makes the list hold <paramref name="items"/> instead, as one change (a reset): for a list loaded afresh. What
    /// follows it change by change keeps what it built for the items that stay, by its keys.
    /// </summary>
    public void Reset(IEnumerable<T> items)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(items);
        var before = _items.Count;
        // Copied before clearing unless a collection of its own: a sequence may be worked out from this list (sorted,
        // filtered), and would read it emptied.
        var next = items is ICollection<T> ? items : items.ToArray();
        _items.Clear();
        _items.AddRange(next);
        if (before == 0 && _items.Count == 0) return;
        Changed(new ListChange(ListChangeKind.Reset, 0, _items.Count, 0), countChanged: _items.Count != before);
    }

    /// <summary>
    /// Has <paramref name="follower"/> told of every change from now on, as it is made, in order, before anything
    /// reading the list runs: for what keeps something of its own for each item (the rows of a list) and changes only
    /// what a change touched. It mustn't change the list, or stop following, while it is told. Disposing the result
    /// stops it.
    /// </summary>
    /// <remarks>
    /// The follower is told while the change is being made, perhaps in the middle of a batch or a computation: it
    /// records what changed and schedules its work (writing a signal its own effect reads), rather than doing it there.
    /// It is told as an event handler runs: what it reads subscribes nothing, and the effects its writes set off run
    /// with the list's readers, after it was told.
    /// </remarks>
    public IDisposable Follow(Action<ListChange> follower)
    {
        ArgumentNullException.ThrowIfNull(follower);
        Verify();
        if (_followerCount == _followers.Length) Array.Resize(ref _followers, Math.Max(2, _followers.Length * 2));
        _followers[_followerCount++] = follower;
        return new Following(this, follower);
    }

    /// <summary>How many follow the list change by change.</summary>
    internal int FollowerCount => _followerCount;

    private void Unfollow(Action<ListChange> follower)
    {
        var index = Array.IndexOf(_followers, follower, 0, _followerCount);
        if (index < 0) return;
        Array.Copy(_followers, index + 1, _followers, index, _followerCount - index - 1);
        _followers[--_followerCount] = null!;
    }

    private int IndexOfUntracked(T item)
    {
        for (var i = 0; i < _items.Count; i++)
        {
            if (_comparer.Equals(_items[i], item)) return i;
        }
        return -1;
    }

    private void Verify()
    {
        _contents.VerifyAccess();
        if (_telling) throw new InvalidOperationException("A list's follower changed it while it was told of a change; schedule the change instead.");
    }

    private void Changed(ListChange change, bool countChanged)
    {
        var runtime = ReactiveRuntime.Current;
        if (_followerCount > 0)
        {
            // Told as an event handler runs (see Reactive.Detached): what a follower reads subscribes nothing, and the
            // effects its writes set off run with the list's own readers, once it is no longer being told.
            var observer = runtime.Observer;
            var owner = runtime.Owner;
            runtime.Observer = null;
            runtime.Owner = null;
            runtime.BatchDepth++;
            _telling = true;
            try
            {
                for (var i = 0; i < _followerCount; i++) _followers[i](change);
            }
            finally
            {
                _telling = false;
                runtime.BatchDepth--;
                runtime.Observer = observer;
                runtime.Owner = owner;
            }
        }
        if (countChanged) _count.NotifyObservers(NodeState.Dirty);
        _contents.NotifyObservers(NodeState.Dirty);
        runtime.FlushIfIdle();
    }

    public override string ToString() => $"ReactiveList({_items.Count} items)";

    /// <summary>A node of the graph that is never read for a value of its own: what reads the count, or the items.</summary>
    private sealed class ListNode : SourceNode;

    private sealed class UntrackedView(List<T> items) : IReadOnlyList<T>
    {
        public T this[int index] => items[index];

        public int Count => items.Count;

        public IEnumerator<T> GetEnumerator() => items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => items.GetEnumerator();
    }

    private sealed class Following(ReactiveList<T> list, Action<ListChange> follower) : IDisposable
    {
        private ReactiveList<T>? _list = list;

        public void Dispose()
        {
            if (_list is null) return;
            _list.Verify();
            _list.Unfollow(follower);
            _list = null;
        }
    }
}
