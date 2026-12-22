using Cis.Platform;
using Cis.Reactive;

namespace Cis.UI;

/// <summary>
/// What every list that makes only the rows in view shares: rows of one height (or tiles, given an
/// <see cref="ItemWidth"/>) recycled as the list scrolls, laid out and drawn for what the visible rows cost. A list says
/// how many items there are and makes its rows; this lays them out, hands them the indices coming into view and keeps
/// their indices as items come, go and move.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="VirtualList"/> is told how many items there are and makes rows from their indices;
/// <see cref="VirtualList{T}"/> follows a <see cref="ReactiveList{T}"/>, so how many items there are is the list's
/// own, not settable from outside: a count that strayed from the items would have rows read past them.
/// </para>
/// <para>
/// Each item is an element made by the list (a row, or with <see cref="ItemWidth"/> a cell of one); "row" below means
/// that element. Rows belong to the list and are disposed with it.
/// </para>
/// <para>
/// The list is as tall as its rows together and as wide as it is given, whatever its rows ask for (or, scrolling
/// across, as wide as <see cref="MinRowWidth"/> where it is given less), and a row measured
/// again lays out nothing above the list (unless, with no <see cref="RowHeight"/> given, it grows the rows). Give it a bounded height (a fixed one, or a star row of a grid): in
/// unlimited height it would be as tall as all its rows, and make them all.
/// </para>
/// </remarks>
public abstract class VirtualListBase : Scroller
{
    private int _count;
    private float _rowHeight = 32;
    // A row height given, at the user's text size (see RowHeight), as last measured.
    private float _grownRowHeight = 32;
    // With no row height given: the tallest the rows asked for since the list was last measured.
    private float _measuredHeight;
    // Whether the list is to be measured again because rows laid out asked for more than it had measured.
    private bool _grewInLayout;
    private float _itemWidth = float.NaN;
    private float _columnSpacing;
    private float _minRowWidth = float.NaN;
    // Items to a row, as last arranged (0 before the first arrange).
    private int _columns;
    private bool _arranging;

    private Row[] _rows = [];
    private int _rowCount;
    // The range of items made into rows, [first, last).
    private int _first;
    private int _last;
    private bool[] _covered = [];

    private protected VirtualListBase()
    {
    }

    /// <summary>Makes a row showing the item whose index the signal holds.</summary>
    private protected abstract Element CreateRow(IReadOnlySignal<int> index);

    /// <summary>
    /// A row was made, showing the item whose index the signal holds, before it is added: for a list that follows
    /// something of each row's item for as long as the row lives.
    /// </summary>
    private protected virtual void OnRowMade(Element row, IReadOnlySignal<int> index)
    {
    }

    /// <summary>What a row reads as to assistive technology: an item of a list.</summary>
    private protected virtual AccessibilityRole ItemRole => Platform.AccessibilityRole.ListItem;

    /// <summary>
    /// How many items there are, read so that what reads it runs again when it changes: a row that asks about its item
    /// while the items change runs again once the list knows how many there are. The signal is made when first read.
    /// </summary>
    internal int TrackedCount => (_countSignal ??= new Signal<int>(_count)).Value;

    private Signal<int>? _countSignal;

    /// <summary>How many items there are: the concrete list's to say, each in its own way.</summary>
    private protected int ItemCount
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
    /// <remarks>
    /// A height given is the rows' at the standard text size: where the user's text size grows the rows' text, the
    /// rows grow in the proportion the body text does (<see cref="Element.GrowWithText"/>), so text that fitted still
    /// fits, and keep the height given where it doesn't (at the standard size, or under
    /// <see cref="Element.ScalesText"/> false).
    /// </remarks>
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
            _grownRowHeight = value;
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

    /// <summary>
    /// With <see cref="Scroller.HorizontalScroll"/>, the least width the rows are laid out at: as wide as the view until
    /// the view is narrower than this, then this wide, scrolling across, as a table whose columns together are wider
    /// than the view does. NaN (the default) lays them out as wide as the view; in unlimited width, the list asks for
    /// this.
    /// </summary>
    public float MinRowWidth
    {
        get => _minRowWidth;
        set
        {
            if (!float.IsNaN(value) && !(value >= 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A least width is zero or more and finite, or NaN for none.");
            }
            if (_minRowWidth.Equals(value)) return;
            _minRowWidth = value;
            InvalidateContentMeasure();
        }
    }

    /// <summary>
    /// The width rows are laid out at in a view <paramref name="viewport"/> wide: the view's, or scrolling across, at
    /// least <see cref="MinRowWidth"/>.
    /// </summary>
    private float RowWidthIn(float viewport)
    {
        var width = float.IsFinite(viewport) ? viewport : 0;
        return HorizontalScroll && !float.IsNaN(_minRowWidth) ? MathF.Max(width, _minRowWidth) : width;
    }

    private protected override float WidthAcross(float viewport) => RowWidthIn(viewport);

    /// <summary>How many items are in a row, as last laid out (one before then, or without an <see cref="ItemWidth"/>).</summary>
    public int Columns => Math.Max(1, _columns);

    /// <summary>How many rows have been made (those in view, and spares kept hidden after the view shrank).</summary>
    public int RowCount => _rowCount;

    /// <summary>The row at <paramref name="index"/> among those made (<see cref="RowCount"/>), in no order.</summary>
    private protected Element RowAt(int index) => _rows[index].Element;

    /// <summary>Where the row made for item <paramref name="itemIndex"/> is, in the list's coordinates; null when it isn't made.</summary>
    private protected Rect? AreaOfItem(int itemIndex)
    {
        if (RowOfItem(itemIndex) is not { } element) return null;
        var row = element.BoundsInWindow;
        var list = BoundsInWindow;
        return new Rect(row.X - list.X, row.Y - list.Y, row.Width, row.Height);
    }

    /// <summary>The row showing the item at <paramref name="itemIndex"/>, or null when none does.</summary>
    private protected Element? RowOfItem(int itemIndex)
    {
        for (var i = 0; i < _rowCount; i++)
        {
            if (_rows[i].Index.Peek() == itemIndex && _rows[i].Element.IsVisible) return _rows[i].Element;
        }
        return null;
    }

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
    /// show them at their new indices, so they keep their items. <see cref="ItemCount"/> is the caller's to set.
    /// </summary>
    private protected void ItemsInserted(int index, int count)
    {
        for (var i = 0; i < _rowCount; i++)
        {
            var at = _rows[i].Index.Peek();
            if (at >= index) Reindex(_rows[i], at + count);
        }
        InvalidateContentArrange();
    }

    /// <summary>
    /// <paramref name="count"/> items were removed from <paramref name="index"/> on: rows showing them are hidden (to
    /// be given other items), those after show their items at their new indices. <see cref="ItemCount"/> is the caller's to set.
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

    /// <summary>
    /// The height rows are laid out at: the one given, at the user's text size, or the one they ask for (0 before any
    /// is made).
    /// </summary>
    private protected float LaidRowHeight => float.IsNaN(_rowHeight) ? _measuredHeight : _grownRowHeight;

    private bool MeasuresRows => float.IsNaN(_rowHeight);

    protected override Size MeasureContent(Size available)
    {
        var width = RowWidthIn(available.Width);
        var columns = ColumnsIn(width);
        var grewInLayout = _grewInLayout;
        _grewInLayout = false;
        if (MeasuresRows)
        {
            // The rows made, or the first item's if none is, measured again at the width they get. Measured again
            // because rows laid out asked for more, the list keeps that: they were laid out at the width their edges
            // were rounded to, which may wrap text that this width does not, and starting again here would give the
            // shorter height, lay them out taller again, and so on.
            if (_rowCount == 0 && _count > 0) MakeRow(0);
            if (!grewInLayout) _measuredHeight = 0;
            MeasureRows(Cell(width, columns));
        }
        else
        {
            _grownRowHeight = GrowWithText(_rowHeight);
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
    /// <remarks>
    /// The list's measure reads what the rows shown ask for, which changes without the list being measured again (a
    /// row's text changing lays it out again, and grows the rows if it asks for more, but doesn't shrink them): when a
    /// row has changed, what the list kept for other spaces is forgotten, so measured in one of them it measures the
    /// rows as they are now, as it would had it kept nothing.
    /// </remarks>
    private bool MeasureRows(float cell)
    {
        var tallest = _measuredHeight;
        var changed = false;
        for (var i = 0; i < _rowCount; i++)
        {
            var row = _rows[i].Element;
            if (!row.IsVisible) continue;
            changed |= row.NeedsMeasure;
            row.Measure(new Size(cell, float.PositiveInfinity));
            tallest = MathF.Max(tallest, row.DesiredSize.Height);
        }
        if (changed) ForgetContentMeasures();
        if (tallest <= _measuredHeight) return false;
        _measuredHeight = tallest;
        return true;
    }

    protected override Size ArrangeContent(Size size)
    {
        var width = RowWidthIn(size.Width);
        var columns = ColumnsIn(width);
        var extent = new Size(width, Lines(columns) * LaidRowHeight);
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
            Realize(first, last, width);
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
        // Whether the rows shown or the items they show changed: what the list measures from them did.
        var shownChanged = false;
        for (var offset = 0; offset < needed; offset++)
        {
            if (_covered[offset]) continue;
            var item = first + offset;
            shownChanged = true;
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
        for (var i = next; i < free; i++)
        {
            shownChanged |= _rows[i].Element.IsVisible;
            _rows[i].Element.IsVisible = false;
        }
        if (MeasuresRows && shownChanged) ForgetContentMeasures();

        var columns = Columns;
        var cell = Cell(width, columns);
        // Rows taller than those before them grow them all: the list is measured again, with its new extent.
        if (MeasuresRows && MeasureRows(cell))
        {
            _grewInLayout = true;
            InvalidateContentMeasure();
        }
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
        OnRowMade(element, index);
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

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Count", ElementDetails.Number(_count));
        details.Add("RowHeight", float.IsNaN(RowHeight) || RowHeight <= 0 ? "measured" : ElementDetails.Number(RowHeight));
        details.Add("Rows", ElementDetails.Number(RowCount));
        base.AddDetails(details);
    }
}
