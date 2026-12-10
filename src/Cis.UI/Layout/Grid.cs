namespace Cis.UI;

/// <summary>How a grid track (a row or a column) is sized.</summary>
public enum GridUnit
{
    /// <summary>As large as what is in it asks for.</summary>
    Auto,

    /// <summary>A fixed length in logical units.</summary>
    Pixel,

    /// <summary>A share of the space left after fixed and auto tracks, in proportion to its weight.</summary>
    Fill,
}

/// <summary>The size of a grid row or column: fixed, sized to content, or a weighted share of what is left.</summary>
public readonly record struct GridLength
{
    private GridLength(float value, GridUnit unit)
    {
        Value = value;
        Unit = unit;
    }

    /// <summary>The length in logical units (<see cref="GridUnit.Pixel"/>) or the weight (<see cref="GridUnit.Fill"/>).</summary>
    public float Value { get; }

    public GridUnit Unit { get; }

    public static GridLength Auto => new(0, GridUnit.Auto);

    /// <summary>A share of the space left, in proportion to <paramref name="weight"/> among the fill tracks.</summary>
    public static GridLength Fill(float weight = 1)
    {
        if (!(weight > 0) || !float.IsFinite(weight)) throw new ArgumentOutOfRangeException(nameof(weight), weight, "A weight is positive and finite.");
        return new GridLength(weight, GridUnit.Fill);
    }

    public static GridLength Pixels(float length)
    {
        if (!(length >= 0) || !float.IsFinite(length)) throw new ArgumentOutOfRangeException(nameof(length), length, "A length is zero or more, and finite.");
        return new GridLength(length, GridUnit.Pixel);
    }

    /// <summary>A fixed length.</summary>
    public static implicit operator GridLength(float length) => Pixels(length);

    public override string ToString() => Unit switch
    {
        GridUnit.Auto => "Auto",
        GridUnit.Fill => Value == 1 ? "Fill()" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Fill({Value})"),
        _ => Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>The cell a grid child occupies: its row and column, and how many of each it spans.</summary>
public readonly record struct GridCell(int Row, int Column, int RowSpan = 1, int ColumnSpan = 1);

/// <summary>
/// A panel that places its children in the cells of rows and columns. Each track is fixed, sized to what is in it,
/// or a weighted share of the space the others leave. A child occupies one cell or spans several, and is placed
/// in it by its own alignment.
/// </summary>
/// <remarks>
/// <para>
/// A grid without rows (or columns) has one fill row (or column). A cell past the last row or column is in the last.
/// Along an axis with unlimited space (in a scroll view), fill tracks are sized to their content like auto ones.
/// </para>
/// <para>
/// Measuring works as WPF's grid does, in passes: children in no fill track are measured first, which sizes the auto
/// tracks; fill tracks share what is left; then children in fill tracks are measured with their tracks' sizes. If they
/// grow an auto track along an axis with fill tracks, the space left is shared out again and those children measured once
/// more. Children spanning several auto tracks spread what they need beyond those tracks evenly over them; children
/// spanning a fill track along an axis with limited space are measured in what their tracks have there, auto ones
/// included, and grow none of them (as in WPF), so a scroll view down the side of a fill row and an auto one below it
/// scrolls instead of stretching the auto row.
/// </para>
/// </remarks>
public class Grid : Panel
{
    private GridLength[] _rows = [];
    private GridLength[] _columns = [];
    private float _rowSpacing;
    private float _columnSpacing;
    private GridCell[] _cells = [];

    private readonly Axis _x = new();
    private readonly Axis _y = new();

    public Grid()
    {
    }

    /// <summary>The rows, top to bottom; none means one fill row.</summary>
    public IReadOnlyList<GridLength> Rows
    {
        get => _rows;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _rows = [.. value];
            InvalidateMeasure();
        }
    }

    /// <summary>The columns, left to right; none means one fill column.</summary>
    public IReadOnlyList<GridLength> Columns
    {
        get => _columns;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _columns = [.. value];
            InvalidateMeasure();
        }
    }

    /// <summary>The space between rows.</summary>
    public float RowSpacing
    {
        get => _rowSpacing;
        set
        {
            CheckSpacing(value);
            if (_rowSpacing == value) return;
            _rowSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The space between columns.</summary>
    public float ColumnSpacing
    {
        get => _columnSpacing;
        set
        {
            CheckSpacing(value);
            if (_columnSpacing == value) return;
            _columnSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Adds <paramref name="child"/> in a cell (for collection initializers: <c>{ label, 0, 1 }</c>).</summary>
    public void Add(Element child, int row, int column, int rowSpan = 1, int columnSpan = 1)
    {
        var cell = CheckCell(new GridCell(row, column, rowSpan, columnSpan));
        Add(child);
        _cells[ChildCount - 1] = cell;
    }

    /// <summary>The cell <paramref name="child"/> occupies.</summary>
    /// <exception cref="ArgumentException">It isn't a child of the grid.</exception>
    public GridCell GetCell(Element child) => _cells[IndexOf(child)];

    /// <summary>Moves <paramref name="child"/> to another cell.</summary>
    /// <exception cref="ArgumentException">It isn't a child of the grid.</exception>
    public void SetCell(Element child, int row, int column, int rowSpan = 1, int columnSpan = 1)
    {
        var index = IndexOf(child);
        var cell = CheckCell(new GridCell(row, column, rowSpan, columnSpan));
        if (_cells[index] == cell) return;
        _cells[index] = cell;
        InvalidateMeasure();
    }

    internal override void MoveChild(Element child, int index)
    {
        var cell = GetCell(child);
        base.MoveChild(child, index);
        _cells[IndexOf(child)] = cell;
    }

    protected override void OnChildAdded(int index, Element child)
    {
        base.OnChildAdded(index, child);
        var count = ChildCount;
        if (_cells.Length < count) Array.Resize(ref _cells, Math.Max(4, _cells.Length * 2));
        Array.Copy(_cells, index, _cells, index + 1, count - 1 - index);
        _cells[index] = new GridCell(0, 0);
    }

    protected override void OnChildRemoved(int index, Element child)
    {
        base.OnChildRemoved(index, child);
        var count = ChildCount;
        Array.Copy(_cells, index + 1, _cells, index, count - index);
        _cells[count] = default;
    }

    protected override Size MeasureOverride(Size available)
    {
        _x.Reset(_columns, _columnSpacing, available.Width);
        _y.Reset(_rows, _rowSpacing, available.Height);
        var children = Children;

        // Children in no fill track: they size the auto tracks (and fill tracks along unlimited axes, which act as auto).
        for (var i = 0; i < children.Length; i++)
        {
            var (x, y) = Spans(i);
            if (_x.HasFill(x) || _y.HasFill(y)) continue;
            MeasureChild(children[i], x, y);
        }
        _x.GrowAutoFromSpans(this, isX: true, fillPass: false);
        _y.GrowAutoFromSpans(this, isX: false, fillPass: false);
        _x.ShareFill(available.Width);
        _y.ShareFill(available.Height);

        // Children in fill tracks, measured with the fill tracks' shares; if they grow auto tracks, once more.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < children.Length; i++)
            {
                var (x, y) = Spans(i);
                if (!_x.HasFill(x) && !_y.HasFill(y)) continue;
                MeasureChild(children[i], x, y);
            }
            var grewX = _x.GrowAutoFromSpans(this, isX: true, fillPass: true);
            var grewY = _y.GrowAutoFromSpans(this, isX: false, fillPass: true);
            if (!grewX && !grewY) break;
            _x.ShareFill(available.Width);
            _y.ShareFill(available.Height);
        }

        return new Size(_x.DesiredLength(), _y.DesiredLength());
    }

    protected override void ArrangeOverride(Rect content)
    {
        _x.ShareFinal(content.Width);
        _y.ShareFinal(content.Height);
        _x.Place();
        _y.Place();
        var children = Children;
        for (var i = 0; i < children.Length; i++)
        {
            var (x, y) = Spans(i);
            children[i].Arrange(new Rect(content.X + _x.Offset(x), content.Y + _y.Offset(y), _x.Length(x), _y.Length(y)));
        }
    }

    private void MeasureChild(Element child, Span x, Span y) =>
        child.Measure(new Size(_x.Available(x), _y.Available(y)));

    /// <summary>The tracks child <paramref name="index"/> spans, clamped to the tracks there are.</summary>
    private (Span X, Span Y) Spans(int index)
    {
        var cell = _cells[index];
        return (_x.Clamp(cell.Column, cell.ColumnSpan), _y.Clamp(cell.Row, cell.RowSpan));
    }

    private int IndexOf(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var index = IndexOfChild(child);
        if (index < 0) throw new ArgumentException("The element isn't a child of the grid.", nameof(child));
        return index;
    }

    private static GridCell CheckCell(GridCell cell)
    {
        if (cell.Row < 0 || cell.Column < 0) throw new ArgumentOutOfRangeException(nameof(cell), cell, "Rows and columns count from 0.");
        if (cell.RowSpan < 1 || cell.ColumnSpan < 1) throw new ArgumentOutOfRangeException(nameof(cell), cell, "A cell spans at least one row and one column.");
        return cell;
    }

    private static void CheckSpacing(float value)
    {
        if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Spacing is zero or more.");
    }

    /// <summary>The first track and how many.</summary>
    private readonly record struct Span(int Start, int Count);

    /// <summary>The tracks along one axis: their kinds, sizes and offsets, kept between layouts.</summary>
    private sealed class Axis
    {
        private GridUnit[] _units = [];
        private float[] _values = [];
        private float[] _sizes = [];
        // What fill tracks' content asks for, for the grid's desired size.
        private float[] _fillContent = [];
        private float[] _offsets = [];
        private bool[] _isFill = [];
        // Under unlimited space, what each track's content asked for when measured, and which fill tracks keep that
        // size when arranging.
        private float[] _measured = [];
        private bool[] _keepsMeasured = [];
        private int _count;
        private float _spacing;
        private float _fillWeight;
        // Whether the space was unlimited when measured: fill tracks were then sized as auto ones.
        private bool _unlimited;

        public void Reset(GridLength[] definitions, float spacing, float available)
        {
            _count = Math.Max(1, definitions.Length);
            if (_units.Length < _count)
            {
                _units = new GridUnit[_count];
                _values = new float[_count];
                _sizes = new float[_count];
                _fillContent = new float[_count];
                _offsets = new float[_count];
                _isFill = new bool[_count];
                _measured = new float[_count];
                _keepsMeasured = new bool[_count];
            }
            _spacing = spacing;
            var limited = float.IsFinite(available);
            _unlimited = !limited;
            _fillWeight = 0;
            for (var i = 0; i < _count; i++)
            {
                var definition = definitions.Length == 0 ? GridLength.Fill() : definitions[i];
                // With unlimited space there is nothing to share: fill tracks are sized to content.
                var unit = definition.Unit == GridUnit.Fill && !limited ? GridUnit.Auto : definition.Unit;
                _units[i] = unit;
                _isFill[i] = definition.Unit == GridUnit.Fill;
                _values[i] = definition.Value;
                _sizes[i] = unit == GridUnit.Pixel ? definition.Value : 0;
                _fillContent[i] = 0;
                if (unit == GridUnit.Fill) _fillWeight += definition.Value;
            }
        }

        public Span Clamp(int start, int count)
        {
            var first = Math.Min(start, _count - 1);
            return new Span(first, Math.Min(count, _count - first));
        }

        public bool HasFill(Span span)
        {
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                if (_units[i] == GridUnit.Fill) return true;
            }
            return false;
        }

        /// <summary>
        /// The space to measure a child spanning <paramref name="span"/> in: unlimited along an auto track, unless the
        /// span takes in a fill track too, which bounds it: then the tracks' sizes, the auto ones' as they are now.
        /// </summary>
        public float Available(Span span)
        {
            var hasFill = HasFill(span);
            var length = (span.Count - 1) * _spacing;
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                if (_units[i] == GridUnit.Auto && !hasFill) return float.PositiveInfinity;
                length += _sizes[i];
            }
            return length;
        }

        /// <summary>
        /// Grows auto tracks to what the children measured in this pass ask for: those spanning one track first, then
        /// those spanning several, spreading what they need beyond their tracks over the auto ones evenly. Notes what
        /// children in fill tracks ask for. Returns whether an auto track grew.
        /// </summary>
        public bool GrowAutoFromSpans(Grid grid, bool isX, bool fillPass)
        {
            var grew = false;
            var children = grid.Children;
            for (var multi = 0; multi < 2; multi++)
            {
                for (var i = 0; i < children.Length; i++)
                {
                    var child = children[i];
                    if (!child.IsVisible) continue;
                    var (x, y) = grid.Spans(i);
                    if ((grid._x.HasFill(x) || grid._y.HasFill(y)) != fillPass) continue;
                    var span = isX ? x : y;
                    if ((span.Count > 1) != (multi == 1)) continue;
                    var desired = isX ? child.DesiredSize.Width : child.DesiredSize.Height;
                    grew |= Grow(span, desired);
                }
            }
            return grew;
        }

        private bool Grow(Span span, float desired)
        {
            if (span.Count == 1)
            {
                var i = span.Start;
                if (_units[i] == GridUnit.Fill) _fillContent[i] = MathF.Max(_fillContent[i], desired);
                if (_units[i] != GridUnit.Auto || desired <= _sizes[i]) return false;
                _sizes[i] = desired;
                return true;
            }
            // Spanning a fill track, it is given the space its tracks have (as in WPF): growing the auto tracks it spans
            // to fit would take the space from the fill track, which it was measured in.
            if (HasFill(span)) return false;
            var have = (span.Count - 1) * _spacing;
            var autos = 0;
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                have += _sizes[i];
                if (_units[i] == GridUnit.Auto) autos++;
            }
            if (autos == 0 || desired <= have) return false;
            var each = (desired - have) / autos;
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                if (_units[i] == GridUnit.Auto) _sizes[i] += each;
            }
            return true;
        }

        /// <summary>Shares what fixed and auto tracks leave of <paramref name="length"/> among the fill tracks.</summary>
        public void ShareFill(float length)
        {
            if (_fillWeight <= 0) return;
            var left = length - (_count - 1) * _spacing;
            for (var i = 0; i < _count; i++)
            {
                if (_units[i] != GridUnit.Fill) left -= _sizes[i];
            }
            var unit = float.IsFinite(left) ? MathF.Max(0, left) / _fillWeight : 0;
            for (var i = 0; i < _count; i++)
            {
                if (_units[i] == GridUnit.Fill) _sizes[i] = _values[i] * unit;
            }
        }

        /// <summary>
        /// Sizes the fill tracks for the final <paramref name="length"/>. Measured with limited space, that is sharing
        /// it as measuring did. Measured with unlimited space, the fill tracks were sized to their content as auto
        /// tracks are; given more now (a grid spanning a fill and an auto column, or stretched in an auto one), they
        /// share it by weight, none below what its content asked for.
        /// </summary>
        public void ShareFinal(float length)
        {
            if (!_unlimited)
            {
                ShareFill(length);
                return;
            }
            // Arranging again without measuring starts from what measuring found, not from the last arrangement.
            Array.Copy(_measured, _sizes, _count);
            if (!float.IsFinite(length)) return;
            var left = length - (_count - 1) * _spacing;
            var weight = 0f;
            var content = 0f;
            for (var i = 0; i < _count; i++)
            {
                if (!IsDeclaredFill(i))
                {
                    left -= _sizes[i];
                    continue;
                }
                weight += _values[i];
                content += _sizes[i];
            }
            // No more than content asked for (laid out at the desired size, or squeezed): sizes stay as measured.
            if (weight <= 0 || left <= content) return;
            // Tracks whose share would be below their content keep their content's size; the rest share what is left,
            // until every share is at least its track's content. Each round fixes at least one track, so it ends.
            var fixedSize = _keepsMeasured.AsSpan(0, _count);
            fixedSize.Clear();
            while (true)
            {
                var unit = left / weight;
                var settled = true;
                for (var i = 0; i < _count; i++)
                {
                    if (!IsDeclaredFill(i) || fixedSize[i] || _values[i] * unit >= _sizes[i]) continue;
                    fixedSize[i] = true;
                    left -= _sizes[i];
                    weight -= _values[i];
                    settled = false;
                }
                if (!settled) continue;
                for (var i = 0; i < _count; i++)
                {
                    if (IsDeclaredFill(i) && !fixedSize[i]) _sizes[i] = _values[i] * unit;
                }
                return;
            }
        }

        // A fill track measured as an auto one keeps its weight in _values.
        private bool IsDeclaredFill(int i) => _units[i] == GridUnit.Fill || (_unlimited && _isFill[i]);

        /// <summary>What the tracks need: fixed and auto sizes, and what fill tracks' content asks for.</summary>
        public float DesiredLength()
        {
            Array.Copy(_sizes, _measured, _count);
            var length = (_count - 1) * _spacing;
            for (var i = 0; i < _count; i++) length += _units[i] == GridUnit.Fill ? _fillContent[i] : _sizes[i];
            return length;
        }

        public void Place()
        {
            var offset = 0f;
            for (var i = 0; i < _count; i++)
            {
                _offsets[i] = offset;
                offset += _sizes[i] + _spacing;
            }
        }

        public float Offset(Span span) => _offsets[span.Start];

        public float Length(Span span)
        {
            var length = (span.Count - 1) * _spacing;
            for (var i = span.Start; i < span.Start + span.Count; i++) length += _sizes[i];
            return length;
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Columns", string.Join(", ", Columns.Select(ElementDetails.Length)));
        details.Add("Rows", string.Join(", ", Rows.Select(ElementDetails.Length)));
        details.Add("ColumnSpacing", ElementDetails.Number(ColumnSpacing));
        details.Add("RowSpacing", ElementDetails.Number(RowSpacing));
    }
}
