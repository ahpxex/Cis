using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// What a <c>For</c> over a <see cref="ReactiveList{T}"/> keeps: what it built for each item, in the list's order, kept
/// up to date change by change. An item inserted is built where it went, one removed has what was built for it
/// disposed, one moved has its elements moved, one replaced is built afresh; the rest are left alone, so a change
/// costs what it touched, not a pass over every item.
/// </summary>
/// <remarks>
/// <para>
/// The list tells its changes as they are made (perhaps several in a batch); they are recorded, with the items they
/// brought, and applied in order when the list's effect runs. A reset, and a change made to the list by what was being
/// built for it, are matched afresh instead: what was built for an item whose key is still there stays (moved into
/// its new place), the rest is disposed or built, as the <c>For</c> over a sequence does.
/// </para>
/// <para>
/// Changes are applied one by one, in order, without a limit: a burst of them costs what each costs, as the host's
/// children change one by one anyway. Matching afresh would give a replaced item with the same key what was built for
/// the old one; applying each change keeps the meaning of a change the same however many come together.
/// </para>
/// </remarks>
internal sealed class ListFor<T>
{
    // The key of a null item: a dictionary takes no null key.
    private static readonly object s_null = new();

    private readonly ReactiveList<T> _items;
    private readonly Action<T> _template;
    private readonly Func<T, object>? _key;
    private readonly Region _region;
    private readonly Owner? _owner;
    // What was built for each item, in the list's order; the region's items are the entries' regions, in this order.
    private readonly List<Entry> _entries = [];
    private readonly List<ListChange> _changes = [];
    // The items the recorded insertions and replacements brought, in order.
    private readonly List<T> _brought = [];
    // Written as a change is recorded: the effect applying them reads it.
    private readonly Signal<int> _recorded = new(0);
    private readonly Action _apply;
    // Matched afresh rather than change by change: at first, after a reset, after the list changed while being applied.
    private bool _matchAfresh = true;
    private bool _applying;

    public ListFor(Region region, ReactiveList<T> items, Action<T> template, Func<T, object>? key)
    {
        _region = region;
        _items = items;
        _template = template;
        _key = key;
        _owner = Owner.Current;
        _apply = Apply;
        // The list may outlive what was built from it (a store's list): it lets go of this when the block goes, the
        // cleanup registered before the first build, which may throw (code being hot reloaded).
        var following = items.Follow(Record);
        Reactive.Reactive.OnCleanup(following.Dispose);
        _ = new Effect(() =>
        {
            _ = _recorded.Value;
            Reactive.Reactive.Untracked(_apply);
        });
    }

    private void Record(ListChange change)
    {
        // Matched afresh anyway, a change needs no recording.
        if (!_matchAfresh) Remember(change);
        if (!_applying) _recorded.Value = _recorded.Peek() + 1;
    }

    private void Remember(ListChange change)
    {
        if (change.Kind is ListChangeKind.Reset || _applying)
        {
            // Changes made while applying are relative to a list the entries don't mirror yet: matched afresh after.
            _matchAfresh = true;
            _changes.Clear();
            _brought.Clear();
            return;
        }
        _changes.Add(change);
        if (change.Kind is not (ListChangeKind.Inserted or ListChangeKind.Replaced)) return;
        var items = _items.Peek();
        for (var i = 0; i < change.Count; i++) _brought.Add(items[change.Index + i]);
    }

    private void Apply()
    {
        _applying = true;
        try
        {
            if (!_matchAfresh) ApplyChanges();
            while (_matchAfresh)
            {
                _matchAfresh = false;
                _changes.Clear();
                _brought.Clear();
                MatchAfresh();
            }
        }
        catch
        {
            // Half applied: the entries no longer mirror the list. The next change matches them afresh.
            _matchAfresh = true;
            throw;
        }
        finally
        {
            _applying = false;
            _changes.Clear();
            // The items aren't held past the run: one removed since isn't kept alive.
            _brought.Clear();
        }
    }

    private void ApplyChanges()
    {
        var brought = 0;
        for (var c = 0; c < _changes.Count && !_matchAfresh; c++)
        {
            var change = _changes[c];
            switch (change.Kind)
            {
                case ListChangeKind.Inserted:
                    for (var i = 0; i < change.Count; i++) Build(change.Index + i, _brought[brought++]);
                    break;
                case ListChangeKind.Removed:
                    for (var i = 0; i < change.Count; i++) _entries[change.Index + i].Owner.Dispose();
                    _entries.RemoveRange(change.Index, change.Count);
                    _region.RemoveRange(change.Index, change.Count);
                    break;
                case ListChangeKind.Moved:
                    var moved = _entries[change.Index];
                    _entries.RemoveAt(change.Index);
                    _entries.Insert(change.To, moved);
                    _region.Move(change.Index, change.To);
                    break;
                case ListChangeKind.Replaced:
                    for (var i = 0; i < change.Count; i++)
                    {
                        var at = change.Index + i;
                        _entries[at].Owner.Dispose();
                        _entries.RemoveAt(at);
                        _region.RemoveRange(at, 1);
                        Build(at, _brought[brought++]);
                    }
                    break;
            }
        }
    }

    /// <summary>Builds the template for <paramref name="item"/> as the entry at <paramref name="index"/>.</summary>
    private void Build(int index, T item)
    {
        var entry = new Entry(new Owner(_owner), new Region(_region, index), KeyOf(item));
        _entries.Insert(index, entry);
        Fill(entry, item);
    }

    private void Fill(Entry entry, T item) => entry.Owner.Run(() => Builder.Fill(entry.Region, () => _template(item)));

    /// <summary>
    /// Matches what was built to the list as it is, by keys: what was built for a key still there stays, moved into
    /// its new place, the rest is disposed, and items with new keys are built. Of entries sharing a key, the first is
    /// kept and the others are built afresh.
    /// </summary>
    private void MatchAfresh()
    {
        var items = _items.Peek();
        var kept = new Dictionary<object, Entry>(_entries.Count);
        foreach (var entry in _entries)
        {
            if (!kept.TryAdd(entry.Key, entry)) entry.Owner.Dispose();
        }
        _entries.Clear();
        List<(Entry Entry, T Item)>? pending = null;
        foreach (var item in items)
        {
            var key = KeyOf(item);
            if (!kept.Remove(key, out var entry))
            {
                entry = new Entry(new Owner(_owner), new Region(_region), key);
                (pending ??= []).Add((entry, item));
            }
            _entries.Add(entry);
        }
        foreach (var gone in kept.Values) gone.Owner.Dispose();
        var regions = new Region[_entries.Count];
        for (var i = 0; i < regions.Length; i++) regions[i] = _entries[i].Region;
        _region.Reorder(regions);
        if (pending is null) return;
        foreach (var (entry, item) in pending) Fill(entry, item);
    }

    private object KeyOf(T item) => (_key is null ? item : _key(item)) ?? s_null;

    private readonly record struct Entry(Owner Owner, Region Region, object Key);
}
