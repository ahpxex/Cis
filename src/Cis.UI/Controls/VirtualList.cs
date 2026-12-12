using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// A scrolling list of rows of one height that makes only the rows in view: however many items there are, laying it
/// out and drawing it costs what the visible rows cost. Given an <see cref="ItemWidth"/>, it puts as many items in a
/// row as fit, as a grid of tiles.
/// </summary>
/// <remarks>
/// <para>
/// A row is made once by the function given to the list, with a signal holding the index of the item it shows; the
/// row reads the signal in its bindings (<c>Label(() => items[index.Value].Name)</c>). As the list scrolls,
/// rows that leave the view are given the indices coming into it, and their bindings follow: rows are recycled, never
/// made or destroyed while scrolling. Rows belong to the list and are disposed with it.
/// </para>
/// <para>
/// Each item is an element made by the function given to the list (a row, or with <see cref="ItemWidth"/> a cell of
/// one); "row" below means that element.
/// </para>
/// <para>
/// The list is as tall as its rows together and as wide as it is given, whatever its rows ask for, and a row measured
/// again lays out nothing above the list (unless, with no <see cref="RowHeight"/> given, it grows the rows). Give it a bounded height (a fixed one, or a star row of a grid): in
/// unlimited height it would be as tall as all its rows, and make them all.
/// </para>
/// </remarks>
public class VirtualList : Scroller
{
    private readonly Func<IReadOnlySignal<int>, Element>? _createRow;
    private Func<int, object?>? _itemKey;
    private int _count;
    private float _rowHeight = 32;
    // With no row height given: the tallest the rows asked for since the list was last measured.
    private float _measuredHeight;
    private float _itemWidth = float.NaN;
    private float _columnSpacing;
    // Items to a row, as last arranged (0 before the first arrange).
    private int _columns;
    private bool _arranging;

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

    /// <summary>For a list that makes its rows itself (<see cref="CreateRow"/>).</summary>
    private protected VirtualList()
    {
    }

    /// <summary>Makes a row showing the item whose index the signal holds.</summary>
    private protected virtual Element CreateRow(IReadOnlySignal<int> index) => _createRow!(index);

    /// <summary>What a row reads as to assistive technology: an item of a list.</summary>
    private protected virtual AccessibilityRole ItemRole => Platform.AccessibilityRole.ListItem;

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
            for (var i = 0; i < _rowCount; i++)
            {
                if (_rows[i].Element.IsVisible) Window?.OnAccessibilityItemChanged(_rows[i].Element);
            }
        }
    }

    /// <summary>
    /// How many items there are, read so that what reads it runs again when it changes: a row that asks about its item
    /// while the items change runs again once the list knows how many there are. The signal is made when first read.
    /// </summary>
    internal int TrackedCount => (_countSignal ??= new Signal<int>(_count)).Value;

    private Signal<int>? _countSignal;

    /// <summary>How many items there are.</summary>
    public int Count
    {
        get => _count;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_count == value) return;
            _count = value;
            _countSignal?.Value = value;
            InvalidateContentMeasure();
            Window?.OnAccessibilityStructureChanged(this);
        }
    }

    /// <summary>
    /// The height of every row, in logical units; NaN for the height the rows ask for, measured at the width they get:
    /// the tallest of those made (rows of one template that keep their text to set lines, with
    /// <see cref="Label.MinLines"/>, ask for the same). A row that asks for more than the others grows them all; they
    /// shrink back only when the list is measured again.
    /// </summary>
    public float RowHeight
    {
        get => _rowHeight;
        set
        {
            if (!float.IsNaN(value) && !(value > 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A row height is positive and finite, or NaN for the height the rows ask for.");
            }
            if (_rowHeight.Equals(value)) return;
            _rowHeight = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>
    /// The least width of an item, to put several in a row: as many as fit the list's width (at least one), sharing
    /// what is left over, so the items fill each row; NaN (the default) for one item to a row, as wide as the list.
    /// When the width changes how many fit, the item at the top of the view stays there.
    /// </summary>
    public float ItemWidth
    {
        get => _itemWidth;
        set
        {
            if (!float.IsNaN(value) && !(value > 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "An item width is positive and finite, or NaN for one item to a row.");
            }
            if (_itemWidth.Equals(value)) return;
            _itemWidth = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>The space between the items of a row, when there are several (see <see cref="ItemWidth"/>).</summary>
    public float ColumnSpacing
    {
        get => _columnSpacing;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A spacing is zero or more, and finite.");
            if (_columnSpacing == value) return;
            _columnSpacing = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>How many items are in a row, as last laid out (one before then, or without an <see cref="ItemWidth"/>).</summary>
    public int Columns => Math.Max(1, _columns);

    /// <summary>How many rows have been made (those in view, and spares kept hidden after the view shrank).</summary>
    public int RowCount => _rowCount;

    /// <summary>The row at <paramref name="index"/> among those made (<see cref="RowCount"/>), in no order.</summary>
    private protected Element RowAt(int index) => _rows[index].Element;

    /// <summary>The index of the item the row at <paramref name="index"/> among those made shows (meaningless while it is hidden).</summary>
    private protected int ItemIndexOfRow(int index) => _rows[index].Index.Peek();

    /// <summary>
    /// A row was given the item at <paramref name="index"/> to show as the list scrolled (perhaps the index it had
    /// before it was hidden, which its signal doesn't tell): for a list that hands its rows their items itself.
    /// </summary>
    private protected virtual void OnRowGiven(Element row, int index)
    {
    }

    /// <summary>
    /// <paramref name="count"/> items were inserted at <paramref name="index"/>: rows showing the items from there on
    /// show them at their new indices, so they keep their items, and the list has that many more.
    /// </summary>
    private protected void ItemsInserted(int index, int count)
    {
        for (var i = 0; i < _rowCount; i++)
        {
            var at = _rows[i].Index.Peek();
            if (at >= index) Reindex(_rows[i], at + count);
        }
        Count = _count + count;
        InvalidateContentArrange();
    }

    /// <summary>
    /// <paramref name="count"/> items were removed from <paramref name="index"/> on: rows showing them are hidden (to
    /// be given other items), those after show their items at their new indices, and the list has that many fewer.
    /// </summary>
    private protected void ItemsRemoved(int index, int count)
    {
        for (var i = 0; i < _rowCount; i++)
        {
            var row = _rows[i];
            if (!row.Element.IsVisible) continue;
            var at = row.Index.Peek();
            if (at >= index + count) Reindex(row, at - count);
            else if (at >= index) row.Element.IsVisible = false;
        }
        Count = _count - count;
        InvalidateContentArrange();
    }

    /// <summary>
    /// The item at <paramref name="from"/> moved to <paramref name="to"/> (an index after the move): the rows showing it
    /// and the items it passed show them at their new indices.
    /// </summary>
    private protected void ItemMoved(int from, int to)
    {
        for (var i = 0; i < _rowCount; i++)
        {
            var at = _rows[i].Index.Peek();
            if (at == from) Reindex(_rows[i], to);
            else if (from < to && at > from && at <= to) Reindex(_rows[i], at - 1);
            else if (from > to && at >= to && at < from) Reindex(_rows[i], at + 1);
        }
        InvalidateContentArrange();
    }

    /// <summary>
    /// Gives a row the index its item is at now. To assistive technology it is another item (an item's index is part
    /// of the node standing for it), as a row given another item is.
    /// </summary>
    private void Reindex(Row row, int index)
    {
        if (row.Element.IsVisible) Window?.OnAccessibilityItemChanged(row.Element);
        row.Index.Value = index;
    }

    /// <summary>
    /// Asked each time the rows are arranged, before those in view are found: an item to scroll to, as little as
    /// needed, now that the items are known; -1 (the default) for none.
    /// </summary>
    private protected virtual int IndexToShow() => -1;

    /// <summary>Scrolls as little as needed to show the item at <paramref name="index"/>.</summary>
    public void ScrollToIndex(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count, nameof(index));
        var height = LaidRowHeight;
        ScrollIntoView(new Rect(Offset.X, index / Columns * height, 0, height));
    }

    /// <summary>A list reads as one, its rows as its items: only the rows made, with how many items there are.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.List;

    protected internal override int AccessibilityItemCount => _count;

    private protected override bool ViewportSizeDependsOnContent => false;

    /// <summary>The height rows are laid out at: the one given, or the one they ask for (0 before any is made).</summary>
    private float LaidRowHeight => float.IsNaN(_rowHeight) ? _measuredHeight : _rowHeight;

    private bool MeasuresRows => float.IsNaN(_rowHeight);

    protected override Size MeasureContent(Size available)
    {
        var width = float.IsFinite(available.Width) ? available.Width : 0;
        var columns = ColumnsIn(width);
        if (MeasuresRows)
        {
            // The rows made, or the first item's if none is, measured again at the width they get.
            if (_rowCount == 0 && _count > 0) MakeRow(0);
            _measuredHeight = 0;
            MeasureRows(Cell(width, columns));
        }
        return new(width, Lines(columns) * LaidRowHeight);
    }

    /// <summary>The width of each item in a row of <paramref name="width"/>: the spacing between them, and the rest in equal cells.</summary>
    private float Cell(float width, int columns) =>
        columns == 1 ? width : MathF.Max(0, (width - ((columns - 1) * _columnSpacing)) / columns);

    /// <summary>
    /// Measures the rows shown at <paramref name="cell"/> wide and as tall as they like, and keeps the tallest; true
    /// if that is taller than the rows were.
    /// </summary>
    private bool MeasureRows(float cell)
    {
        var tallest = _measuredHeight;
        for (var i = 0; i < _rowCount; i++)
        {
            var row = _rows[i].Element;
            if (!row.IsVisible) continue;
            row.Measure(new Size(cell, float.PositiveInfinity));
            tallest = MathF.Max(tallest, row.DesiredSize.Height);
        }
        if (tallest <= _measuredHeight) return false;
        _measuredHeight = tallest;
        return true;
    }

    protected override Size ArrangeContent(Size size)
    {
        var columns = ColumnsIn(size.Width);
        var extent = new Size(size.Width, Lines(columns) * LaidRowHeight);
        _arranging = true;
        try
        {
            if (_columns > 0 && columns != _columns)
            {
                // The item at the top stays there: its new row, as far into it as the view was into its old one.
                var top = Offset.Y;
                var height = LaidRowHeight;
                var line = height > 0 ? MathF.Floor(top / height) : 0;
                var item = (int)line * _columns;
                MoveOffsetWhileArranging(new Point(Offset.X, (item / columns * height) + (top - (line * height))), extent);
            }
            _columns = columns;
            if (IndexToShow() is var shown && shown >= 0 && shown < _count)
            {
                // Shown as little as needed, within the extent being arranged to (the items may have just changed).
                var height = LaidRowHeight;
                var top = shown / columns * height;
                var offset = Offset.Y;
                if (top < offset) offset = top;
                else if (top + height > offset + size.Height) offset = MathF.Min(top, top + height - size.Height);
                if (offset != Offset.Y) MoveOffsetWhileArranging(new Point(Offset.X, offset), extent);
            }
            var (first, last) = Visible(size.Height);
            Realize(first, last, size.Width);
        }
        finally
        {
            _arranging = false;
        }
        return extent;
    }

    protected override void OnOffsetChanged()
    {
        // Rows are given new items only when the range in view changes, not on every scroll (nor while being arranged).
        if (_arranging) return;
        var (first, last) = Visible(ViewportSize.Height);
        if (first != _first || last != _last) InvalidateContentArrange();
    }

    /// <summary>How many items fit in a row of <paramref name="width"/>.</summary>
    private int ColumnsIn(float width) =>
        float.IsNaN(_itemWidth) ? 1 : Math.Max(1, (int)MathF.Floor((width + _columnSpacing) / (_itemWidth + _columnSpacing)));

    /// <summary>How many rows <paramref name="columns"/> items to a row make.</summary>
    private int Lines(int columns) => (_count + columns - 1) / columns;

    /// <summary>The range of items in a viewport of <paramref name="height"/> at the current offset: whole rows of them.</summary>
    private (int First, int Last) Visible(float height)
    {
        var rowHeight = LaidRowHeight;
        if (_count == 0 || height <= 0 || rowHeight <= 0) return (0, 0);
        var columns = Columns;
        var top = Offset.Y;
        var lines = Lines(columns);
        var firstLine = Math.Clamp((int)MathF.Floor(top / rowHeight), 0, lines);
        var lastLine = Math.Clamp((int)MathF.Ceiling((top + height) / rowHeight), firstLine, lines);
        return (firstLine * columns, Math.Min(_count, lastLine * columns));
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
                OnRowGiven(row.Element, item);
                row.Element.IsVisible = true;
            }
            else
            {
                MakeRow(item);
            }
        }
        // Rows left over wait, hidden, for the view to grow again.
        for (var i = next; i < free; i++) _rows[i].Element.IsVisible = false;

        var columns = Columns;
        var cell = Cell(width, columns);
        // Rows taller than those before them grow them all: the list is measured again, with its new extent.
        if (MeasuresRows && MeasureRows(cell)) InvalidateContentMeasure();
        var rowHeight = LaidRowHeight;
        for (var i = 0; i < _rowCount; i++)
        {
            var row = _rows[i];
            if (!row.Element.IsVisible) continue;
            var index = row.Index.Value;
            if (!MeasuresRows) row.Element.Measure(new Size(cell, rowHeight));
            row.Element.Arrange(new Rect(index % columns * (cell + _columnSpacing), index / columns * rowHeight, cell, rowHeight));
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
            element = CreateRow(index);
        }
        element.ListItemIndex = index;
        element.ListItemRole = ItemRole;
        FollowKey(element, index);
        if (_rowCount == _rows.Length) Array.Resize(ref _rows, Math.Max(8, _rows.Length * 2));
        _rows[_rowCount++] = new Row(element, index);
        AddContent(element);
    }

    /// <summary>
    /// Makes a row a new node when the key of its item changes while its index stays: a row given another index was
    /// already told (<see cref="Realize"/>).
    /// </summary>
    private void FollowKey(Element row, Signal<int> index)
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

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Count", ElementDetails.Number(Count));
        details.Add("RowHeight", float.IsNaN(RowHeight) || RowHeight <= 0 ? "measured" : ElementDetails.Number(RowHeight));
        details.Add("Rows", ElementDetails.Number(RowCount));
        base.AddDetails(details);
    }
}
