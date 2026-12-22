using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>Which way a table's rows are sorted by a column.</summary>
public enum SortDirection : byte
{
    /// <summary>Smallest (or first in order) at the top.</summary>
    Ascending,

    /// <summary>Largest (or last in order) at the top.</summary>
    Descending,
}

/// <summary>How a <see cref="Table{T}"/>'s rows are sorted: by the column whose <see cref="TableColumn{T}.Key"/> is <paramref name="Column"/>, in <paramref name="Direction"/>.</summary>
public readonly record struct TableSort(string Column, SortDirection Direction);

/// <summary>
/// A column of a <see cref="Table{T}"/>: its heading, what its cells show of each item (text, or an element the app
/// makes), how wide it is and whether its heading sorts the rows.
/// </summary>
/// <remarks>A column belongs to one table, from when the table is made until it is disposed.</remarks>
public sealed class TableColumn<T>
{
    /// <summary>The width a column has unless given one.</summary>
    public const float DefaultWidth = 120;

    /// <summary>The least width a column has unless given one.</summary>
    public const float DefaultMinWidth = 40;

    private readonly string _key;
    private float _width = DefaultWidth;
    private readonly float _minWidth = DefaultMinWidth;
    private readonly Alignment _alignment = Alignment.Start;

    /// <param name="header">The column's heading.</param>
    /// <param name="text">What a cell shows of its row's item, on one line, ending in an ellipsis where it doesn't fit; signals it reads are followed.</param>
    public TableColumn(string header, Func<T, string?> text)
        : this(header)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    /// <param name="header">The column's heading.</param>
    /// <param name="cell">Makes what a cell shows for the item the signal holds, as a row is given other items (one element, clipped to the cell).</param>
    public TableColumn(string header, Func<IReadOnlySignal<T>, Element> cell)
        : this(header)
    {
        ArgumentNullException.ThrowIfNull(cell);
        Cell = cell;
    }

    /// <summary>For markup, which makes its cells from a block (see <c>Markup.Column</c>).</summary>
    internal TableColumn(string header, Action<IReadOnlySignal<T>> template)
        : this(header)
    {
        Template = template;
    }

    private TableColumn(string header)
    {
        ArgumentNullException.ThrowIfNull(header);
        Header = header;
        _key = header;
    }

    /// <summary>The column's heading, read out as the column's name.</summary>
    public string Header { get; }

    /// <summary>What names the column in a <see cref="TableSort"/>: its heading unless given one. Unique among a table's columns.</summary>
    public string Key
    {
        get => _key;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            _key = value;
        }
    }

    /// <summary>
    /// How wide the column is, in logical units (never less than <see cref="MinWidth"/>): changed by the app, or by the
    /// user dragging the divider after its heading. A column that <see cref="Fills"/> is at least this wide.
    /// </summary>
    public float Width
    {
        get => MathF.Max(_width, _minWidth);
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A width is positive and finite.");
            var before = Width;
            _width = value;
            if (Width != before) WidthChanged?.Invoke();
        }
    }

    /// <summary>The least width the column has, however narrow it is made.</summary>
    public float MinWidth
    {
        get => _minWidth;
        init
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A width is positive and finite.");
            _minWidth = value;
        }
    }

    /// <summary>
    /// Whether the column takes the room the columns leave in a table wider than they are together, shared with the
    /// other columns that fill; false (the default) leaves that room empty after the last column.
    /// </summary>
    public bool Fills { get; init; }

    /// <summary>Where the heading and a text cell's text sit across the column: <see cref="Alignment.Start"/> (the default), <see cref="Alignment.Center"/> or <see cref="Alignment.End"/> (for numbers).</summary>
    public Alignment Alignment
    {
        get => _alignment;
        init
        {
            if (value == Alignment.Stretch) throw new ArgumentOutOfRangeException(nameof(value), value, "A column's text sits at its start, center or end.");
            _alignment = value;
        }
    }

    /// <summary>Whether pressing the heading sorts the rows by the column (see <see cref="Table{T}.Sort"/>).</summary>
    public bool Sortable { get; init; }

    /// <summary>Raised when <see cref="Width"/> changes.</summary>
    public event Action? WidthChanged;

    internal Func<T, string?>? Text { get; }

    internal Func<IReadOnlySignal<T>, Element>? Cell { get; set; }

    internal Action<IReadOnlySignal<T>>? Template { get; }

    // For markup: the width as the app binds it, applied once the table is made.
    internal Binding<float>? WidthBinding { get; set; }

    // The table the column belongs to, while it does.
    internal object? Owner { get; set; }
}

/// <summary>
/// Items in rows, each told in the same columns, as a file list with its name, size and date: a <see cref="ListBox{T}"/>
/// (rows made only in view, selected one or many, kept by item) whose rows are cells under a row of column headings.
/// </summary>
/// <remarks>
/// <para>
/// The columns are set when the table is made. Each is as wide as its <see cref="TableColumn{T}.Width"/>, which the
/// user changes by dragging the divider after its heading; columns that <see cref="TableColumn{T}.Fills"/> share the
/// room left in a wider table. Together wider than the table, they scroll across, the headings with them; down, the
/// headings stay. A text cell shows its text on one line, ending in an ellipsis where it doesn't fit.
/// </para>
/// <para>
/// Pressing a sortable column's heading sorts by it (<see cref="Sort"/>), ascending, and again descending; an arrow on
/// the heading shows which way. The table doesn't reorder the items itself: the app sorts them as
/// <see cref="SortChanged"/> says (resetting the list keeps the selection, as it is kept by item).
/// </para>
/// <para>
/// The rows are one stop for Tab, as a list box's; the headings are one more, after them: Left and Right, Home and End
/// move among them, Space and Enter sort by the one with focus, Option (Alt) with Left and Right narrows and widens its
/// column, and Down goes to the rows (Up from the first row comes back). Left and Right in the rows scroll across.
/// </para>
/// <para>
/// It reads as a table: its column headers (sort buttons, saying which way the rows are sorted by theirs), then its
/// rows, each of cells that know their column. Out of scope: focus and editing in a cell, moving columns, columns that
/// stay as the rest scroll across, and rows of different heights.
/// </para>
/// </remarks>
public class Table<T> : ListBox<T>
{
    /// <summary>The space between a cell's edges and what it shows, and between a heading's and its text.</summary>
    internal const float CellInset = 8;

    private readonly TableColumn<T>[] _columns;
    private readonly HeaderRow _header;
    // Where each column starts in a row of _laidWidth, and where the last ends.
    private readonly float[] _offsets;
    private float _laidWidth = float.NaN;
    private TableSort? _sort;

    /// <param name="items">The items, followed until the table is disposed.</param>
    /// <param name="columns">The columns, in order: at least one, their keys unique, none another table's.</param>
    /// <param name="itemKey">
    /// What stands for an item (an id it holds), compared with <see cref="object.Equals(object?, object?)"/>: the
    /// selection is kept by it. The item itself without one.
    /// </param>
    public Table(ReactiveList<T> items, IReadOnlyList<TableColumn<T>> columns, Func<T, object?>? itemKey = null)
        : base(items, itemKey)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count == 0) throw new ArgumentException("A table has at least one column.", nameof(columns));
        _columns = [.. columns];
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in _columns)
        {
            if (column is null) throw new ArgumentException("A column is null.", nameof(columns));
            if (column.Owner is not null) throw new ArgumentException($"The column '{column.Header}' belongs to another table.", nameof(columns));
            if (column.Cell is null && column.Text is null) throw new ArgumentException($"The column '{column.Header}' makes no cells.", nameof(columns));
            if (!keys.Add(column.Key)) throw new ArgumentException($"Two columns have the key '{column.Key}'.", nameof(columns));
        }
        foreach (var column in _columns)
        {
            column.Owner = this;
            column.WidthChanged += OnColumnWidthChanged;
        }
        _offsets = new float[_columns.Length + 1];
        HorizontalScroll = true;
        MinRowWidth = TotalWidth();
        _header = new HeaderRow(this);
        SetHeader(_header);
    }

    /// <summary>The table's columns, in order (not <see cref="VirtualListBase.Columns"/>, how many items a list puts in a row).</summary>
    public IReadOnlyList<TableColumn<T>> TableColumns => _columns;

    /// <summary>
    /// How the rows are sorted, as the headings show it; null (the default) for not by any column. The user sets it by
    /// pressing a sortable column's heading; the app sorts the items as it says.
    /// </summary>
    /// <exception cref="ArgumentException">No column has the key it names.</exception>
    public TableSort? Sort
    {
        get => _sort;
        set
        {
            if (_sort == value) return;
            if (value is { } sort && IndexOfColumn(sort.Column) < 0) throw new ArgumentException($"No column has the key '{sort.Column}'.", nameof(value));
            var before = _sort;
            _sort = value;
            _header.ShowSort(before, value);
            SortChanged?.Invoke();
        }
    }

    /// <summary>Raised when <see cref="Sort"/> changes, by the user or by the app.</summary>
    public event Action? SortChanged;

    /// <summary>Sorts by <paramref name="column"/>, as pressing its heading does: ascending, or the other way if it is sorted by it already.</summary>
    internal void SortBy(TableColumn<T> column) =>
        Sort = _sort is { } sort && sort.Column == column.Key
            ? sort with { Direction = sort.Direction == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending }
            : new TableSort(column.Key, SortDirection.Ascending);

    private int IndexOfColumn(string key)
    {
        for (var i = 0; i < _columns.Length; i++)
        {
            if (_columns[i].Key == key) return i;
        }
        return -1;
    }

    private float TotalWidth()
    {
        var total = 0f;
        foreach (var column in _columns) total += column.Width;
        return total;
    }

    /// <summary>
    /// Where each column starts in a row <paramref name="width"/> wide, and (last) where the last one ends: one after
    /// another at their widths, those that fill sharing what is left.
    /// </summary>
    internal ReadOnlySpan<float> OffsetsIn(float width)
    {
        if (width != _laidWidth)
        {
            _laidWidth = width;
            var total = 0f;
            var fills = 0;
            foreach (var column in _columns)
            {
                total += column.Width;
                if (column.Fills) fills++;
            }
            var share = fills > 0 && float.IsFinite(width) ? MathF.Max(0, width - total) / fills : 0;
            var x = 0f;
            for (var i = 0; i < _columns.Length; i++)
            {
                _offsets[i] = x;
                x += _columns[i].Width + (_columns[i].Fills ? share : 0);
            }
            _offsets[^1] = x;
        }
        return _offsets;
    }

    /// <summary>
    /// How wide <paramref name="column"/> shows in the view as it is now, its width and the share it takes of the room
    /// left if it fills; as the next layout lays it out, so it is right between a change and that layout.
    /// </summary>
    internal float ShownWidth(TableColumn<T> column)
    {
        if (!column.Fills) return column.Width;
        var total = 0f;
        var fills = 0;
        foreach (var each in _columns)
        {
            total += each.Width;
            if (each.Fills) fills++;
        }
        return column.Width + (MathF.Max(0, ViewportSize.Width - total) / fills);
    }

    /// <summary>
    /// The width that shows <paramref name="column"/> <paramref name="shown"/> wide in the view as it is, as a divider
    /// dragged or stepped to there: that width itself, but for a column that fills, which shows its share of the room
    /// the columns leave besides. Where they leave room with it that wide, and other columns fill too, it is narrower,
    /// by as much as its share of what that frees makes up; with no other column filling, no width shows it narrower
    /// than the room left beside the others, and it is given the width (its edge stays until they take the room).
    /// At least its least width.
    /// </summary>
    internal float WidthShowing(TableColumn<T> column, float shown)
    {
        if (column.Fills)
        {
            var others = 0f;
            var fills = 0;
            foreach (var each in _columns)
            {
                if (each.Fills) fills++;
                if (each != column) others += each.Width;
            }
            // What the column and the room it shares in come to: with a width under it, the room left is shared out.
            var room = ViewportSize.Width - others;
            if (shown < room && fills > 1) shown = ((fills * shown) - room) / (fills - 1);
        }
        return MathF.Max(column.MinWidth, shown);
    }

    /// <summary>
    /// A column's width changed: the rows are at least as wide as the columns together, and every row made and the
    /// headings are laid out again (a column that fills may take up the change, leaving the rows as wide as they were).
    /// </summary>
    private void OnColumnWidthChanged()
    {
        _laidWidth = float.NaN;
        MinRowWidth = TotalWidth();
        _header.InvalidateMeasure();
        for (var i = 0; i < RowCount; i++) ((ListBoxRow<T>)RowAt(i)).Content.InvalidateMeasure();
    }

    private protected override Element MakeContent(IReadOnlySignal<T> item) => new Cells(this, item);

    internal override Thickness RowPadding => default;

    private protected override AccessibilityRole ItemRole => Platform.AccessibilityRole.TableRow;

    /// <summary>A table reads as one: its column headers, then its rows made, with how many there are.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Table;

    protected internal override int AccessibilityColumnCount => _columns.Length;

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        // Up from the first row (or with none current) goes to the headings.
        if (e is { Handled: false, Key: Key.ArrowUp, Modifiers: KeyModifiers.None } && CurrentIndex <= 0)
        {
            e.Handled = _header.FocusCurrent();
            if (e.Handled) return;
        }
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        // Across, the rows scroll.
        if (e.Key == Key.ArrowLeft) e.Handled = ScrollBy(-LineHeight, 0);
        else if (e.Key == Key.ArrowRight) e.Handled = ScrollBy(LineHeight, 0);
    }

    protected override void OnDisposed()
    {
        foreach (var column in _columns)
        {
            column.WidthChanged -= OnColumnWidthChanged;
            column.Owner = null;
        }
        base.OnDisposed();
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Columns", ElementDetails.Number(_columns.Length));
        details.Add("Sort", _sort is { } sort ? $"{sort.Column} {sort.Direction}" : "none");
        base.AddDetails(details);
    }

    // ---- headings ----------------------------------------------------------------------------------------------

    /// <summary>
    /// The row of headings over the columns, each at its column, with a divider after each column to drag; a line
    /// under them, and a short one between each two.
    /// </summary>
    private sealed class HeaderRow : Element
    {
        private readonly Table<T> _table;
        private readonly HeaderCell[] _cells;
        private readonly Divider[] _dividers;
        // The heading that is the headings' stop for Tab.
        private int _current;

        public HeaderRow(Table<T> table)
        {
            _table = table;
            var columns = table._columns;
            _cells = new HeaderCell[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                _cells[i] = new HeaderCell(this, columns[i], i) { Focusable = i == 0 };
                AddChild(_cells[i]);
            }
            // A divider after every column but a last one that fills: that one ends where the table does.
            var dividers = columns[^1].Fills ? columns.Length - 1 : columns.Length;
            _dividers = new Divider[dividers];
            for (var i = 0; i < dividers; i++)
            {
                _dividers[i] = new Divider(_cells[i]);
                AddChild(_dividers[i]);
            }
        }

        public Table<T> Table => _table;

        public int Count => _cells.Length;

        /// <summary>Shows the sort that was <paramref name="before"/> as gone, and <paramref name="now"/> on its column's heading.</summary>
        public void ShowSort(TableSort? before, TableSort? now)
        {
            if (before is { } was && _table.IndexOfColumn(was.Column) is var from and >= 0) _cells[from].ShowSort(null);
            if (now is { } sort && _table.IndexOfColumn(sort.Column) is var to and >= 0) _cells[to].ShowSort(sort.Direction);
        }

        /// <summary>Gives focus to the heading that is the headings' stop; false if it can't take it.</summary>
        public bool FocusCurrent() => _cells[_current].Focus();

        /// <summary>Moves the headings' stop to <paramref name="index"/> and gives it focus.</summary>
        public void MoveTo(int index)
        {
            index = Math.Clamp(index, 0, _cells.Length - 1);
            if (index != _current)
            {
                _cells[_current].Focusable = false;
                _current = index;
                _cells[index].Focusable = true;
            }
            _cells[index].Focus();
        }

        protected override Size MeasureOverride(Size available)
        {
            var height = 0f;
            for (var i = 0; i < _cells.Length; i++)
            {
                _cells[i].Measure(new Size(_table._columns[i].Width, float.PositiveInfinity));
                height = MathF.Max(height, _cells[i].DesiredSize.Height);
            }
            foreach (var divider in _dividers) divider.Measure(available);
            // A line under the headings.
            return new Size(_table.TotalWidth(), height + 1);
        }

        protected override void ArrangeOverride(Rect content)
        {
            var offsets = _table.OffsetsIn(content.Width);
            var height = MathF.Max(0, content.Height - 1);
            for (var i = 0; i < _cells.Length; i++)
            {
                _cells[i].Arrange(new Rect(content.X + offsets[i], content.Y, offsets[i + 1] - offsets[i], height));
            }
            // Centered on the edge after its column, but within the row: the last column's edge is grabbed from inside.
            for (var i = 0; i < _dividers.Length; i++)
            {
                var x = MathF.Max(0, MathF.Min(offsets[i + 1] - (Divider.Reach / 2), content.Width - Divider.Reach));
                _dividers[i].Arrange(new Rect(content.X + x, content.Y, Divider.Reach, height));
            }
        }

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var bounds = Bounds;
            var offsets = _table.OffsetsIn(bounds.Width);
            context.FillRectangle(new Rect(0, bounds.Height - 1, bounds.Width, 1), theme.Border);
            // Between each two headings, a line a little shorter than they are.
            var inset = MathF.Min(6, bounds.Height / 4);
            for (var i = 1; i < _cells.Length; i++)
            {
                context.FillRectangle(new Rect(MathF.Round(offsets[i]) - 1, inset, 1, MathF.Max(0, bounds.Height - 1 - (2 * inset))), theme.Border);
            }
        }
    }

    /// <summary>
    /// A column's heading: its text (semibold, in the secondary color) and, while the rows are sorted by it, an arrow
    /// saying which way. Pressed, a sortable one sorts by its column. It reads as a column header.
    /// </summary>
    private sealed class HeaderCell : ButtonBase
    {
        private readonly HeaderRow _row;
        private readonly TableColumn<T> _column;
        private readonly int _index;
        private readonly HeaderText _text;
        private readonly Icon _arrow = new() { Size = 10, IsVisible = false };
        private SortDirection? _sorted;

        public Table<T> Table => _row.Table;

        public HeaderCell(HeaderRow row, TableColumn<T> column, int index)
        {
            _row = row;
            _column = column;
            _index = index;
            _text = new HeaderText { Text = column.Header, MaxLines = 1 };
            Content = new HeaderContent(this);
            // Pressing a heading sorts the rows; the keyboard stays where it is, as a Mac table's does.
            FocusOnPress = false;
        }

        public TableColumn<T> Column => _column;

        public Label Text => _text;

        public Icon Arrow => _arrow;

        public void ShowSort(SortDirection? direction)
        {
            if (_sorted == direction) return;
            _sorted = direction;
            _arrow.IsVisible = direction is not null;
            if (direction is { } way) _arrow.Source = way == SortDirection.Ascending ? Icons.ChevronUp : Icons.ChevronDown;
            NotifyAccessibilityChanged(AccessibilityChanges.States);
        }

        protected override Thickness DefaultPadding => new(CellInset, 5);

        protected override void OnClick()
        {
            base.OnClick();
            if (_column.Sortable) Table.SortBy(_column);
        }

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.ColumnHeader;

        protected internal override AccessibilityActions DefaultAccessibilityActions => _column.Sortable ? AccessibilityActions.Press : AccessibilityActions.None;

        protected internal override int AccessibilityColumnIndex => _index;

        protected internal override AccessibilitySortDirection AccessibilitySortDirection => _sorted switch
        {
            SortDirection.Ascending => Platform.AccessibilitySortDirection.Ascending,
            SortDirection.Descending => Platform.AccessibilitySortDirection.Descending,
            _ => Platform.AccessibilitySortDirection.None,
        };

        protected internal override void OnKeyDown(KeyEventArgs e)
        {
            if (!e.Handled)
            {
                var alt = e.Modifiers == KeyModifiers.Alt;
                var plain = e.Modifiers == KeyModifiers.None;
                switch (e.Key)
                {
                    case Key.ArrowLeft when alt:
                    case Key.ArrowRight when alt:
                        // From what it shows, as the divider drags: a column that fills shows wider than its width.
                        _column.Width = Table.WidthShowing(_column, Table.ShownWidth(_column) + (e.Key == Key.ArrowLeft ? -Divider.Step : Divider.Step));
                        e.Handled = true;
                        return;
                    case Key.ArrowLeft when plain:
                        _row.MoveTo(_index - 1);
                        e.Handled = true;
                        return;
                    case Key.ArrowRight when plain:
                        _row.MoveTo(_index + 1);
                        e.Handled = true;
                        return;
                    case Key.Home when plain:
                        _row.MoveTo(0);
                        e.Handled = true;
                        return;
                    case Key.End when plain:
                        _row.MoveTo(_row.Count - 1);
                        e.Handled = true;
                        return;
                    case Key.ArrowDown when plain:
                        Table.Focus();
                        e.Handled = true;
                        return;
                    case Key.ArrowUp or Key.PageUp or Key.PageDown when plain:
                        // Not the rows' to move from here.
                        e.Handled = true;
                        return;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
            if (_column.Sortable && IsEnabled && (IsPressed || IsPointerOver))
            {
                context.FillRectangle(bounds, IsPressed ? theme.ControlFillPressed : theme.ControlFillHover);
            }
            if (IsFocusVisible) context.DrawFocusRingWithin(theme, bounds, theme.ControlCornerRadius);
        }

        internal override void AddDetails(ElementDetails details)
        {
            details.Add("Column", ElementDetails.Quote(_column.Key));
            details.Add("Sorted", _sorted?.ToString() ?? "no");
            base.AddDetails(details);
        }
    }

    /// <summary>A heading's text and arrow: the arrow at its end (room kept for it where the column sorts), the text before it where the column's alignment puts it.</summary>
    private sealed class HeaderContent : Element
    {
        private const float ArrowRoom = 14;
        private readonly HeaderCell _cell;

        public HeaderContent(HeaderCell cell)
        {
            _cell = cell;
            AddChild(cell.Text);
            AddChild(cell.Arrow);
        }

        private float Room => _cell.Column.Sortable ? ArrowRoom : 0;

        protected override Size MeasureOverride(Size available)
        {
            var room = Room;
            _cell.Text.Measure(new Size(MathF.Max(0, available.Width - room), available.Height));
            _cell.Arrow.Measure(available);
            var text = _cell.Text.DesiredSize;
            return new Size(MathF.Min(available.Width, text.Width + room), MathF.Max(text.Height, _cell.Arrow.DesiredSize.Height));
        }

        protected override void ArrangeOverride(Rect content)
        {
            // The arrow keeps to the side away from where the text is aligned, so a heading's text lines up with its
            // column's cells: after the text in a column aligned to its start or center, before it in one aligned to
            // its end.
            var room = Room;
            var end = _cell.Column.Alignment == Alignment.End;
            var width = MathF.Max(0, content.Width - room);
            var start = end ? content.X + room : content.X;
            var text = MathF.Min(width, _cell.Text.DesiredSize.Width);
            var x = _cell.Column.Alignment switch
            {
                Alignment.Center => (width - text) / 2,
                Alignment.End => width - text,
                _ => 0,
            };
            _cell.Text.Arrange(new Rect(start + x, content.Y, text, content.Height));
            var arrow = _cell.Arrow.DesiredSize;
            var arrowX = end ? content.X + ((room - arrow.Width) / 2) : content.Right - arrow.Width;
            _cell.Arrow.Arrange(new Rect(arrowX, content.Y + ((content.Height - arrow.Height) / 2), arrow.Width, arrow.Height));
        }
    }

    /// <summary>A heading's text: semibold, in the secondary color.</summary>
    private sealed class HeaderText : Label
    {
        public HeaderText()
        {
            Style = LabelStyle.Secondary;
            VerticalAlignment = Alignment.Center;
        }

        private protected override float DefaultFontWeight(FontDescription font) => 600;
    }

    /// <summary>
    /// Where the edge after a column is dragged to make it wider or narrower: a strip over the edge with the resizing
    /// pointer. The column is at least its least width; a drag cancelled puts it back.
    /// </summary>
    private sealed class Divider : Element
    {
        /// <summary>How wide the strip that can be grabbed is, centered on the edge.</summary>
        public const float Reach = 8;

        /// <summary>How far Option (Alt) with Left or Right changes a column's width.</summary>
        public const float Step = 10;

        private readonly HeaderCell _cell;
        private readonly TableColumn<T> _column;
        private bool _dragging;
        private long _pointer;
        private float _start;
        private float _startWidth;
        // How wide the column showed as the drag started: wider than its width when it fills the room left.
        private float _shown;

        public Divider(HeaderCell cell)
        {
            _cell = cell;
            _column = cell.Column;
            Cursor = PointerCursor.ResizeLeftRight;
        }

        /// <summary>A finger drags it across to size the column, rather than scrolling the table.</summary>
        private protected override TouchDrags DefaultTouchDrags => TouchDrags.Horizontal;

        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override bool UsesPresses => true;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary) return;
            e.Capture(this);
            _dragging = true;
            _pointer = e.PointerId;
            _start = e.Position.X;
            _startWidth = _column.Width;
            _shown = _cell.Table.ShownWidth(_column);
            e.Handled = true;
        }

        protected internal override void OnPointerMove(PointerEventArgs e)
        {
            base.OnPointerMove(e);
            if (!_dragging || e.PointerId != _pointer) return;
            // The edge follows the pointer: the column is as wide as it showed, and as much wider or narrower as the
            // pointer has moved. A column that fills shows at least the room left beside the others, so made narrower
            // than that its edge stays until the others take the room.
            _column.Width = _cell.Table.WidthShowing(_column, _shown + (e.Position.X - _start));
            e.Handled = true;
        }

        protected internal override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (!_dragging || e.PointerId != _pointer) return;
            _dragging = false;
            e.Handled = true;
        }

        protected internal override void OnPointerCancel(PointerEventArgs e)
        {
            base.OnPointerCancel(e);
            if (!_dragging) return;
            _dragging = false;
            _column.Width = _startWidth;
        }

        internal override void AddDetails(ElementDetails details) => details.Add("Column", ElementDetails.Quote(_column.Key));
    }

    // ---- rows --------------------------------------------------------------------------------------------------

    /// <summary>What a row shows: a cell for each column, at its column.</summary>
    private sealed class Cells : Element
    {
        private readonly Table<T> _table;
        private readonly Cell[] _cells;

        public Cells(Table<T> table, IReadOnlySignal<T> item)
        {
            _table = table;
            var columns = table._columns;
            _cells = new Cell[columns.Length];
            for (var i = 0; i < columns.Length; i++)
            {
                var column = columns[i];
                _cells[i] = new Cell(i, column.Text is { } text ? TextOf(column, text, item) : column.Cell!(item));
                AddChild(_cells[i]);
            }
        }

        private static Label TextOf(TableColumn<T> column, Func<T, string?> text, IReadOnlySignal<T> item)
        {
            var label = new Label { MaxLines = 1, VerticalAlignment = Alignment.Center, HorizontalAlignment = column.Alignment };
            label.Bind(() => text(item.Value) ?? "", value => label.Text = value, "the cell's text");
            return label;
        }

        protected override Size MeasureOverride(Size available)
        {
            var offsets = float.IsFinite(available.Width) ? _table.OffsetsIn(available.Width) : default;
            var height = 0f;
            var width = 0f;
            for (var i = 0; i < _cells.Length; i++)
            {
                var column = offsets.IsEmpty ? _table._columns[i].Width : offsets[i + 1] - offsets[i];
                _cells[i].Measure(new Size(column, available.Height));
                height = MathF.Max(height, _cells[i].DesiredSize.Height);
                width += column;
            }
            return new Size(width, height);
        }

        protected override void ArrangeOverride(Rect content)
        {
            var offsets = _table.OffsetsIn(content.Width);
            for (var i = 0; i < _cells.Length; i++)
            {
                _cells[i].Arrange(new Rect(content.X + offsets[i], content.Y, offsets[i + 1] - offsets[i], content.Height));
            }
        }
    }

    /// <summary>One cell: what it shows, inset from its edges and clipped to them. It reads as a cell of its column.</summary>
    private sealed class Cell : Element
    {
        private readonly int _index;

        public Cell(int index, Element content)
        {
            _index = index;
            ClipToBounds = true;
            AddChild(content);
        }

        protected override Thickness DefaultPadding => new(CellInset, 4);

        protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Cell;

        protected internal override int AccessibilityColumnIndex => _index;
    }
}
