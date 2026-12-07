namespace Cis.UI;

/// <summary>How a grid track (a row or a column) is sized.</summary>
public enum GridUnit
{
    /// <summary>As large as what is in it asks for.</summary>
    Auto,

    /// <summary>A fixed length in logical units.</summary>
    Pixel,

    /// <summary>A share of the space left after fixed and auto tracks, in proportion to its weight.</summary>
    Star,
}

/// <summary>The size of a grid row or column: fixed, sized to content, or a weighted share of what is left.</summary>
public readonly record struct GridLength
{
    private GridLength(float value, GridUnit unit)
    {
        Value = value;
        Unit = unit;
    }

    /// <summary>The length in logical units (<see cref="GridUnit.Pixel"/>) or the weight (<see cref="GridUnit.Star"/>).</summary>
    public float Value { get; }

    public GridUnit Unit { get; }

    public static GridLength Auto => new(0, GridUnit.Auto);

    /// <summary>A share of the space left, in proportion to <paramref name="weight"/> among the star tracks.</summary>
    public static GridLength Star(float weight = 1)
    {
        if (!(weight > 0) || !float.IsFinite(weight)) throw new ArgumentOutOfRangeException(nameof(weight), weight, "A weight is positive and finite.");
        return new GridLength(weight, GridUnit.Star);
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
        GridUnit.Star => Value == 1 ? "*" : $"{Value}*",
        _ => Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}

/// <summary>The cell a grid child occupies: its row and column, and how many of each it spans.</summary>
public readonly record struct GridCell(int Row, int Column, int RowSpan = 1, int ColumnSpan = 1);

/// <summary>
/// A panel that places its children in the cells of rows and columns. Each track is fixed, sized to what is in it,
/// or a weighted share (star) of the space the others leave. A child occupies one cell or spans several, and is placed
/// in it by its own alignment.
/// </summary>
/// <remarks>
/// <para>
/// A grid without rows (or columns) has one star row (or column). A cell past the last row or column is in the last.
/// Along an axis with unlimited space (in a scroll view), star tracks are sized to their content like auto ones.
/// </para>
/// <para>
/// Measuring works as WPF's grid does, in passes: children in no star track are measured first, which sizes the auto
/// tracks; star tracks share what is left; then children in star tracks are measured with their tracks' sizes. If they
/// grow an auto track along an axis with star tracks, the stars are shared out again and those children measured once
/// more. Children spanning several auto tracks spread what they need beyond those tracks evenly over them.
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

    /// <summary>The rows, top to bottom; none means one star row.</summary>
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

    /// <summary>The columns, left to right; none means one star column.</summary>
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

        // Children in no star track: they size the auto tracks (and stars along unlimited axes, which act as auto).
        for (var i = 0; i < children.Length; i++)
        {
            var (x, y) = Spans(i);
            if (_x.HasStar(x) || _y.HasStar(y)) continue;
            MeasureChild(children[i], x, y);
        }
        _x.GrowAutoFromSpans(this, isX: true, starPass: false);
        _y.GrowAutoFromSpans(this, isX: false, starPass: false);
        _x.ShareStars(available.Width);
        _y.ShareStars(available.Height);

        // Children in star tracks, measured with the stars' shares; if they grow auto tracks, once more.
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < children.Length; i++)
            {
                var (x, y) = Spans(i);
                if (!_x.HasStar(x) && !_y.HasStar(y)) continue;
                MeasureChild(children[i], x, y);
            }
            var grewX = _x.GrowAutoFromSpans(this, isX: true, starPass: true);
            var grewY = _y.GrowAutoFromSpans(this, isX: false, starPass: true);
            if (!grewX && !grewY) break;
            _x.ShareStars(available.Width);
            _y.ShareStars(available.Height);
        }

        return new Size(_x.DesiredLength(), _y.DesiredLength());
    }

    protected override void ArrangeOverride(Rect content)
    {
        _x.ShareStars(content.Width);
        _y.ShareStars(content.Height);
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
        // What star tracks' content asks for, for the grid's desired size.
        private float[] _starContent = [];
        private float[] _offsets = [];
        private int _count;
        private float _spacing;
        private float _starWeight;

        public void Reset(GridLength[] definitions, float spacing, float available)
        {
            _count = Math.Max(1, definitions.Length);
            if (_units.Length < _count)
            {
                _units = new GridUnit[_count];
                _values = new float[_count];
                _sizes = new float[_count];
                _starContent = new float[_count];
                _offsets = new float[_count];
            }
            _spacing = spacing;
            var limited = float.IsFinite(available);
            _starWeight = 0;
            for (var i = 0; i < _count; i++)
            {
                var definition = definitions.Length == 0 ? GridLength.Star() : definitions[i];
                // With unlimited space there is nothing to share: stars are sized to content.
                var unit = definition.Unit == GridUnit.Star && !limited ? GridUnit.Auto : definition.Unit;
                _units[i] = unit;
                _values[i] = definition.Value;
                _sizes[i] = unit == GridUnit.Pixel ? definition.Value : 0;
                _starContent[i] = 0;
                if (unit == GridUnit.Star) _starWeight += definition.Value;
            }
        }

        public Span Clamp(int start, int count)
        {
            var first = Math.Min(start, _count - 1);
            return new Span(first, Math.Min(count, _count - first));
        }

        public bool HasStar(Span span)
        {
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                if (_units[i] == GridUnit.Star) return true;
            }
            return false;
        }

        /// <summary>The space to measure a child spanning <paramref name="span"/> in: unlimited along an auto track.</summary>
        public float Available(Span span)
        {
            var length = (span.Count - 1) * _spacing;
            for (var i = span.Start; i < span.Start + span.Count; i++)
            {
                if (_units[i] == GridUnit.Auto) return float.PositiveInfinity;
                length += _sizes[i];
            }
            return length;
        }

        /// <summary>
        /// Grows auto tracks to what the children measured in this pass ask for: those spanning one track first, then
        /// those spanning several, spreading what they need beyond their tracks over the auto ones evenly. Notes what
        /// children in star tracks ask for. Returns whether an auto track grew.
        /// </summary>
        public bool GrowAutoFromSpans(Grid grid, bool isX, bool starPass)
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
                    if ((grid._x.HasStar(x) || grid._y.HasStar(y)) != starPass) continue;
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
                if (_units[i] == GridUnit.Star) _starContent[i] = MathF.Max(_starContent[i], desired);
                if (_units[i] != GridUnit.Auto || desired <= _sizes[i]) return false;
                _sizes[i] = desired;
                return true;
            }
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

        /// <summary>Shares what fixed and auto tracks leave of <paramref name="length"/> among the star tracks.</summary>
        public void ShareStars(float length)
        {
            if (_starWeight <= 0) return;
            var left = length - (_count - 1) * _spacing;
            for (var i = 0; i < _count; i++)
            {
                if (_units[i] != GridUnit.Star) left -= _sizes[i];
            }
            var unit = float.IsFinite(left) ? MathF.Max(0, left) / _starWeight : 0;
            for (var i = 0; i < _count; i++)
            {
                if (_units[i] == GridUnit.Star) _sizes[i] = _values[i] * unit;
            }
        }

        /// <summary>What the tracks need: fixed and auto sizes, and what star tracks' content asks for.</summary>
        public float DesiredLength()
        {
            var length = (_count - 1) * _spacing;
            for (var i = 0; i < _count; i++) length += _units[i] == GridUnit.Star ? _starContent[i] : _sizes[i];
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
}
