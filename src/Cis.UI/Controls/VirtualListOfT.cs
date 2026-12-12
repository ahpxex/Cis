using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A <see cref="VirtualList"/> of the items of a <see cref="ReactiveList{T}"/>, following it change by change: a row is
/// made with a signal holding the item it shows, rather than its index. An item inserted, removed or moved shifts the
/// rows below it, which keep their items and so change nothing they show; only rows coming into view, and those showing
/// an item replaced, are given another item. One item added to a list of thousands rebinds one row.
/// </summary>
/// <remarks>
/// <para>
/// The list follows the items as they change (in the middle of a batch too), so a row never shows an index past them.
/// It lets go of them when it is disposed: the items may live longer, in the app's model.
/// </para>
/// <para>
/// To assistive technology, a row is the item at its index: a row whose item moves to another index, or is replaced by
/// one with another key, reads as another item. A row hidden as its item went keeps that item till it is given
/// another, as the view grows or scrolls.
/// </para>
/// </remarks>
public class VirtualList<T> : VirtualList
{
    private readonly ReactiveList<T> _items;
    private readonly Func<IReadOnlySignal<T>, Element> _createRow;
    private readonly Func<T, object?>? _itemKey;
    // The item each row shows: handed to the row when it is made, and set as it is given another.
    private readonly Dictionary<Element, Signal<T>> _shown = new(ReferenceEqualityComparer.Instance);

    /// <param name="items">The items, followed until the list is disposed.</param>
    /// <param name="createRow">Makes a row showing the item the signal holds.</param>
    /// <param name="itemKey">
    /// What stands for an item (an id it holds), compared with <see cref="object.Equals(object?, object?)"/>: a row
    /// whose item is replaced by one with the same key stays the same item to assistive technology. The item itself
    /// without one.
    /// </param>
    public VirtualList(ReactiveList<T> items, Func<IReadOnlySignal<T>, Element> createRow, Func<T, object?>? itemKey = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(createRow);
        _items = items;
        _createRow = createRow;
        _itemKey = itemKey;
        Count = items.Peek().Count;
        var following = items.Follow(OnItemsChanged);
        using (Enter()) Reactive.Reactive.OnCleanup(following.Dispose);
    }

    /// <summary>The items shown.</summary>
    public ReactiveList<T> Items => _items;

    private protected override Element CreateRow(IReadOnlySignal<int> index)
    {
        var item = new Signal<T>(_items.Peek()[index.Peek()]);
        var row = _createRow(item);
        _shown[row] = item;
        return row;
    }

    private protected override void OnRowGiven(Element row, int index)
    {
        if (_shown.TryGetValue(row, out var item)) item.Value = _items.Peek()[index];
    }

    protected override void OnContentRemoved(Element content)
    {
        _ = _shown.Remove(content);
        base.OnContentRemoved(content);
    }

    /// <summary>
    /// Follows a change as it is made: the rows' indices and the count stay those of the items, whatever reads them
    /// next. The work is the rows' own bookkeeping (no row is made or laid out here); what it sets off runs after.
    /// </summary>
    private void OnItemsChanged(ListChange change)
    {
        switch (change.Kind)
        {
            case ListChangeKind.Inserted:
                ItemsInserted(change.Index, change.Count);
                break;
            case ListChangeKind.Removed:
                ItemsRemoved(change.Index, change.Count);
                break;
            case ListChangeKind.Moved:
                ItemMoved(change.Index, change.To);
                break;
            case ListChangeKind.Replaced:
                Refresh(change.Index, change.Index + change.Count);
                break;
            default:
                Count = _items.Peek().Count;
                Refresh(0, Count);
                InvalidateContentArrange();
                break;
        }
    }

    /// <summary>Gives the rows showing items in [<paramref name="first"/>, <paramref name="last"/>) the items there now.</summary>
    private void Refresh(int first, int last)
    {
        var items = _items.Peek();
        for (var i = 0; i < RowCount; i++)
        {
            var row = RowAt(i);
            if (!row.IsVisible) continue;
            var index = ItemIndexOfRow(i);
            if (index < first || index >= last || !_shown.TryGetValue(row, out var shown)) continue;
            var item = items[index];
            // Another item at the same index: another node to assistive technology, unless it stands for the same one.
            if (!Equals(KeyOf(shown.Peek()), KeyOf(item))) Window?.OnAccessibilityItemChanged(row);
            shown.Value = item;
        }
    }

    private object? KeyOf(T item) => _itemKey is null ? item : _itemKey(item);
}
