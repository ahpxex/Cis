using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A scrolling list of rows of one height that makes only the rows in view: however many items there are, laying it
/// out and drawing it costs what the visible rows cost. It is told how many items there are (<see cref="Count"/>) and
/// makes a row from an item's index. Given an <see cref="VirtualListBase.ItemWidth"/>, it puts as many items in a row
/// as fit, as a grid of tiles.
/// </summary>
/// <remarks>
/// <para>
/// A row is made once by the function given to the list, with a signal holding the index of the item it shows; the
/// row reads the signal in its bindings (<c>Label(() => items[index.Value].Name)</c>). As the list scrolls,
/// rows that leave the view are given the indices coming into it, and their bindings follow: rows are recycled, never
/// made or destroyed while scrolling. Rows belong to the list and are disposed with it.
/// </para>
/// <para>
/// For the items of a <see cref="ReactiveList{T}"/>, use <see cref="VirtualList{T}"/>: it follows them change by
/// change, and keeps its count to theirs.
/// </para>
/// </remarks>
public class VirtualList : VirtualListBase
{
    private readonly Func<IReadOnlySignal<int>, Element>? _createRow;
    private Func<int, object?>? _itemKey;

    /// <param name="createRow">Makes a row showing the item whose index the signal holds.</param>
    public VirtualList(Func<IReadOnlySignal<int>, Element> createRow)
    {
        ArgumentNullException.ThrowIfNull(createRow);
        _createRow = createRow;
    }

    /// <summary>For a list that makes its rows itself (<see cref="CreateRow"/>).</summary>
    private protected VirtualList()
    {
    }

    /// <summary>How many items there are.</summary>
    public int Count
    {
        get => ItemCount;
        set => ItemCount = value;
    }

    /// <summary>
    /// What stands for the item at an index (the item itself, or an id it holds), compared with
    /// <see cref="object.Equals(object?, object?)"/>; null (the default) for items that stay at their indices. A row
    /// that keeps its index but shows another item (one inserted above it, a tree's item expanded above it) is then a
    /// new node to assistive technology, as a row given another index is. Reactive values it reads are followed. Return
    /// an object the item already is or holds: a number boxed afresh at each call allocates as the rows scroll. As a
    /// row's template, it may be asked about an index past the items while they change: answer null there.
    /// </summary>
    public Func<int, object?>? ItemKey
    {
        get => _itemKey;
        set
        {
            if (ReferenceEquals(_itemKey, value)) return;
            _itemKey = value;
            // Told afresh by what the new keys say: every row shows an item known by another key now.
            for (var i = 0; i < RowCount; i++)
            {
                if (RowAt(i) is { IsVisible: true } row) Window?.OnAccessibilityItemChanged(row);
            }
        }
    }

    /// <summary>Makes a row showing the item whose index the signal holds.</summary>
    private protected override Element CreateRow(IReadOnlySignal<int> index) => _createRow!(index);

    /// <summary>
    /// Makes a row a new node when the key of its item changes while its index stays: a row given another index was
    /// already told.
    /// </summary>
    private protected override void OnRowMade(Element row, IReadOnlySignal<int> index)
    {
        var shown = index.Peek();
        object? key = null;
        row.Bind(() => (index.Value, _itemKey?.Invoke(index.Value)), now =>
        {
            var (at, itemKey) = now;
            var same = at == shown && Equals(itemKey, key);
            if (at == shown && !same && row.IsVisible) Window?.OnAccessibilityItemChanged(row);
            shown = at;
            key = itemKey;
        }, "the key of the item shown");
    }
}
