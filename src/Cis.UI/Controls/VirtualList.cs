using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A scrolling list of rows of one height that makes only the rows in view: however many items there are, laying it
/// out and drawing it costs what the visible rows cost.
/// </summary>
/// <remarks>
/// <para>
/// A row is made once by the function given to the list, with a signal holding the index of the item it shows; the
/// row reads the signal in its bindings (<c>new Label().Text(() => items[index.Value].Name)</c>). As the list scrolls,
/// rows that leave the view are given the indices coming into it, and their bindings follow: rows are recycled, never
/// made or destroyed while scrolling. Rows belong to the list and are disposed with it.
/// </para>
/// <para>
/// The list is as tall as its rows together and as wide as it is given, whatever its rows ask for, and a row measured
/// again lays out nothing above the list. Give it a bounded height (a fixed one, or a star row of a grid): in
/// unlimited height it would be as tall as all its rows, and make them all.
/// </para>
/// </remarks>
public class VirtualList : Scroller
{
    private readonly Func<IReadOnlySignal<int>, Element> _createRow;
    private int _count;
    private float _rowHeight = 32;

    private Row[] _rows = [];
    private int _rowCount;
    // The range of items made into rows, [first, last).
    private int _first;
    private int _last;
    private bool[] _covered = [];

    /// <param name="createRow">Makes a row showing the item whose index the signal holds.</param>
    public VirtualList(Func<IReadOnlySignal<int>, Element> createRow)
    {
        ArgumentNullException.ThrowIfNull(createRow);
        _createRow = createRow;
    }

    /// <summary>How many items there are.</summary>
    public int Count
    {
        get => _count;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_count == value) return;
            _count = value;
            InvalidateContentMeasure();
            Window?.OnAccessibilityStructureChanged(this);
        }
    }

    /// <summary>The height of every row, in logical units.</summary>
    public float RowHeight
    {
        get => _rowHeight;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A row height is positive and finite.");
            if (_rowHeight == value) return;
            _rowHeight = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>How many rows have been made (those in view, and spares kept hidden after the view shrank).</summary>
    public int RowCount => _rowCount;

    /// <summary>Scrolls as little as needed to show the item at <paramref name="index"/>.</summary>
    public void ScrollToIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
        ScrollIntoView(new Rect(Offset.X, index * _rowHeight, 0, _rowHeight));
    }

    /// <summary>A list reads as one, its rows as its items: only the rows made, with how many items there are.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.List;

    protected internal override int AccessibilityItemCount => _count;

    private protected override bool ViewportSizeDependsOnContent => false;

    protected override Size MeasureContent(Size available) =>
        new(float.IsFinite(available.Width) ? available.Width : 0, _count * _rowHeight);

    protected override Size ArrangeContent(Size size)
    {
        var (first, last) = Visible(size.Height);
        Realize(first, last, size.Width);
        return new Size(size.Width, _count * _rowHeight);
    }

    protected override void OnOffsetChanged()
    {
        // Rows are given new items only when the range in view changes, not on every scroll.
        var (first, last) = Visible(ViewportSize.Height);
        if (first != _first || last != _last) InvalidateContentArrange();
    }

    /// <summary>The range of items in a viewport of <paramref name="height"/> at the current offset.</summary>
    private (int First, int Last) Visible(float height)
    {
        if (_count == 0 || height <= 0) return (0, 0);
        var top = Offset.Y;
        var first = Math.Clamp((int)MathF.Floor(top / _rowHeight), 0, _count);
        var last = Math.Clamp((int)MathF.Ceiling((top + height) / _rowHeight), first, _count);
        return (first, last);
    }

    /// <summary>Makes rows show items [first, last): rows already showing one keep it, the rest are given the others.</summary>
    private void Realize(int first, int last, float width)
    {
        var needed = last - first;
        if (_covered.Length < needed) _covered = new bool[Math.Max(needed, _covered.Length * 2)];
        Array.Clear(_covered, 0, needed);
        // Rows showing an item still in range keep it; the others are free.
        var free = 0;
        for (var i = 0; i < _rowCount; i++)
        {
            var index = _rows[i].Index.Value;
            if (_rows[i].Element.IsVisible && index >= first && index < last && !_covered[index - first])
            {
                _covered[index - first] = true;
                continue;
            }
            // Free rows gather at the front of the free part: swap into place.
            (_rows[free], _rows[i]) = (_rows[i], _rows[free]);
            free++;
        }
        // Hand out the free rows (then new ones) to the items not covered.
        var next = 0;
        for (var offset = 0; offset < needed; offset++)
        {
            if (_covered[offset]) continue;
            var item = first + offset;
            if (next < free)
            {
                ref var row = ref _rows[next++];
                // Showing another item, the row is another node; a hidden one already ended its node.
                if (row.Element.IsVisible) Window?.OnAccessibilityItemChanged(row.Element);
                row.Index.Value = item;
                row.Element.IsVisible = true;
            }
            else
            {
                MakeRow(item);
            }
        }
        // Rows left over wait, hidden, for the view to grow again.
        for (var i = next; i < free; i++) _rows[i].Element.IsVisible = false;

        for (var i = 0; i < _rowCount; i++)
        {
            var row = _rows[i];
            if (!row.Element.IsVisible) continue;
            row.Element.Measure(new Size(width, _rowHeight));
            row.Element.Arrange(new Rect(0, row.Index.Value * _rowHeight, width, _rowHeight));
        }
        _first = first;
        _last = last;
    }

    private void MakeRow(int item)
    {
        Signal<int> index;
        Element element;
        // The row belongs to the list.
        using (Enter())
        {
            index = new Signal<int>(item);
            element = _createRow(index);
        }
        element.ListItemIndex = index;
        if (_rowCount == _rows.Length) Array.Resize(ref _rows, Math.Max(8, _rows.Length * 2));
        _rows[_rowCount++] = new Row(element, index);
        AddContent(element);
    }

    /// <summary>A row was disposed (by whatever else held it): it is forgotten, and another is made if one is needed.</summary>
    protected override void OnContentRemoved(Element content)
    {
        base.OnContentRemoved(content);
        for (var i = 0; i < _rowCount; i++)
        {
            if (!ReferenceEquals(_rows[i].Element, content)) continue;
            Array.Copy(_rows, i + 1, _rows, i, _rowCount - i - 1);
            _rows[--_rowCount] = default;
            InvalidateContentArrange();
            return;
        }
    }

    private readonly record struct Row(Element Element, Signal<int> Index);
}
