namespace Cis.UI;

/// <summary>Where a flex panel puts its children along its main axis when they leave room over (CSS's <c>justify-content</c>).</summary>
public enum FlexJustify : byte
{
    /// <summary>Together at the start: the left of a row, the top of a column.</summary>
    Start,

    /// <summary>Together in the middle.</summary>
    Center,

    /// <summary>Together at the end.</summary>
    End,

    /// <summary>The first at the start, the last at the end, the room over shared between them.</summary>
    SpaceBetween,

    /// <summary>The room over shared around each child, half of a share before the first and after the last.</summary>
    SpaceAround,

    /// <summary>The room over shared evenly before, between and after the children.</summary>
    SpaceEvenly,
}

/// <summary>
/// A panel that lays its children out along a line as CSS's flexbox does: one after another across (a row) or down
/// (a column), wrapping onto further lines if asked, each child growing into room left over or shrinking when there
/// isn't enough by its own factors (<see cref="SetGrow"/>, <see cref="SetShrink"/>), the room over placed by
/// <see cref="Justify"/>. A <see cref="Spacer"/> grows into the room over, pushing what follows it to the far end.
/// </summary>
/// <remarks>
/// <para>
/// Each child starts at the length it asks for along the line (measured with unlimited room there: its flex basis).
/// With room over, children that grow share it by their grow factors; without enough, children shrink by their shrink
/// factors weighted by their lengths (as CSS does), but no shorter than the least they can be (measured for it with
/// no room, <see cref="Element.MeasureLeast"/>: a label's longest word, a button's text; nothing of a scroll view
/// along the way it scrolls) nor their own minimum. Neither takes a child past its own minimum or
/// maximum length; what one can't take goes to the others. Each child is then measured at its length, so text wraps
/// at the width it gets.
/// </para>
/// <para>
/// Across the line, a child is placed by its own alignment (<see cref="Element.VerticalAlignment"/> in a row): by
/// default it stretches to the line's height, which in a panel that doesn't wrap is the panel's. A child that keeps
/// that default is placed by <see cref="AlignItems"/> instead, when that is set to something else. Wrapped lines are
/// as tall as their tallest child and stack from the panel's start, <see cref="LineSpacing"/> apart.
/// </para>
/// <para>
/// The panel asks for the length its children ask for together (no more than it is offered, once they shrink), so a
/// row placed at its start is no longer than its content; the room over appears when it is given more. Along an axis
/// with unlimited room (in a scroll view) nothing grows or shrinks and a row doesn't wrap.
/// </para>
/// </remarks>
public class Flex : Panel
{
    private Orientation _orientation = Orientation.Horizontal;
    private bool _wrap;
    private FlexJustify _justify;
    private Alignment _alignItems;
    private float _spacing;
    private float _lineSpacing;
    private Item[] _items = [];

    // Reused while laying out: per child, the length along the line it starts at, the least and most it may take, and
    // the length it gets; per line, where its children start and how tall it is.
    private float[] _basis = [];
    private float[] _min = [];
    private float[] _max = [];
    private float[] _length = [];
    private bool[] _frozen = [];
    private int[] _lineStart = [];
    private float[] _lineCross = [];
    private int _lines;
    // The room along the lines they were last laid out in, and the room across the children were measured in.
    private float _laidMain = float.NaN;
    private float _measuredCross = float.NaN;

    public Flex()
    {
    }

    public Flex(Orientation orientation)
    {
        _orientation = orientation;
    }

    /// <summary>Across in a row (the default, as in CSS), or down in a column.</summary>
    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (_orientation == value) return;
            _orientation = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Whether children that don't fit on a line go on to the next (CSS's <c>flex-wrap: wrap</c>).</summary>
    public bool Wrap
    {
        get => _wrap;
        set
        {
            if (_wrap == value) return;
            _wrap = value;
            InvalidateMeasure();
        }
    }

    /// <summary>Where the children go along a line that has room over (after they grew into what they would take).</summary>
    public FlexJustify Justify
    {
        get => _justify;
        set
        {
            if (_justify == value) return;
            _justify = value;
            InvalidateArrange();
        }
    }

    /// <summary>
    /// Where children are placed across their line when their own alignment along that axis is the default,
    /// <see cref="Alignment.Stretch"/>: stretched (the default), or at the start, middle or end at the size they ask for.
    /// </summary>
    public Alignment AlignItems
    {
        get => _alignItems;
        set
        {
            if (_alignItems == value) return;
            _alignItems = value;
            InvalidateArrange();
        }
    }

    /// <summary>The space between neighboring children on a line.</summary>
    public float Spacing
    {
        get => _spacing;
        set
        {
            CheckSpacing(value);
            if (_spacing == value) return;
            _spacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>The space between wrapped lines.</summary>
    public float LineSpacing
    {
        get => _lineSpacing;
        set
        {
            CheckSpacing(value);
            if (_lineSpacing == value) return;
            _lineSpacing = value;
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// How much of the room left over on its line <paramref name="child"/> takes, as a share among the children that
    /// grow: 0 (the default, but 1 for a <see cref="Spacer"/>) for none.
    /// </summary>
    /// <exception cref="ArgumentException">It isn't a child of the panel.</exception>
    public void SetGrow(Element child, float grow)
    {
        CheckFactor(grow);
        ref var item = ref _items[IndexOf(child)];
        if (item.Grow == grow) return;
        item.Grow = grow;
        InvalidateMeasure();
    }

    /// <summary>How much of the room left over <paramref name="child"/> takes (see <see cref="SetGrow"/>).</summary>
    public float GetGrow(Element child) => _items[IndexOf(child)].Grow;

    /// <summary>
    /// How much <paramref name="child"/> gives up when its line is too long, as a share among the children that
    /// shrink, weighted by their lengths: 1 (the default, but 0 in a <see cref="StackPanel"/>) to shrink as the others
    /// do, 0 to keep its length.
    /// </summary>
    /// <exception cref="ArgumentException">It isn't a child of the panel.</exception>
    public void SetShrink(Element child, float shrink)
    {
        CheckFactor(shrink);
        ref var item = ref _items[IndexOf(child)];
        if (item.Shrink == shrink) return;
        item.Shrink = shrink;
        InvalidateMeasure();
    }

    /// <summary>How much <paramref name="child"/> gives up when its line is too long (see <see cref="SetShrink"/>).</summary>
    public float GetShrink(Element child) => _items[IndexOf(child)].Shrink;

    private int IndexOf(Element child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var index = IndexOfChild(child);
        if (index < 0) throw new ArgumentException("The element isn't a child of the flex panel.", nameof(child));
        return index;
    }

    internal override void MoveChild(Element child, int index)
    {
        var item = _items[IndexOf(child)];
        base.MoveChild(child, index);
        _items[IndexOf(child)] = item;
    }

    protected override void OnChildAdded(int index, Element child)
    {
        base.OnChildAdded(index, child);
        var count = ChildCount;
        if (_items.Length < count) Array.Resize(ref _items, Math.Max(4, _items.Length * 2));
        Array.Copy(_items, index, _items, index + 1, count - 1 - index);
        _items[index] = new Item(child is Spacer ? 1 : 0, DefaultShrink);
    }

    /// <summary>The shrink factor a child starts with (see <see cref="SetShrink"/>).</summary>
    private protected virtual float DefaultShrink => 1;

    protected override void OnChildRemoved(int index, Element child)
    {
        base.OnChildRemoved(index, child);
        var count = ChildCount;
        Array.Copy(_items, index + 1, _items, index, count - index);
        _items[count] = default;
    }

    protected override Size MeasureOverride(Size available)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var main = horizontal ? available.Width : available.Height;
        var cross = horizontal ? available.Height : available.Width;
        Lay(main, cross, measuring: true);

        var children = Children;
        var length = 0f;
        var across = 0f;
        for (var line = 0; line < _lines; line++)
        {
            // What the line asks for: its children at the lengths they start at, or squeezed to the room there is.
            var (start, end) = LineRange(line);
            var asked = 0f;
            var given = 0f;
            var shown = 0;
            for (var i = start; i < end; i++)
            {
                if (!children[i].IsVisible) continue;
                asked += _basis[i];
                given += _length[i];
                shown++;
            }
            var gaps = shown > 1 ? _spacing * (shown - 1) : 0;
            length = MathF.Max(length, MathF.Min(asked, given) + gaps);
            across += _lineCross[line];
        }
        if (_lines > 1) across += _lineSpacing * (_lines - 1);
        return horizontal ? new Size(length, across) : new Size(across, length);
    }

    protected override void ArrangeOverride(Rect content)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var main = horizontal ? content.Width : content.Height;
        var cross = horizontal ? content.Height : content.Width;
        Lay(main, cross, measuring: false);

        var children = Children;
        var mainStart = horizontal ? content.X : content.Y;
        var lineTop = horizontal ? content.Y : content.X;
        for (var line = 0; line < _lines; line++)
        {
            var (start, end) = LineRange(line);
            // A panel that doesn't wrap has one line, as tall as the panel.
            var lineCross = _wrap ? _lineCross[line] : cross;
            var used = 0f;
            var shown = 0;
            for (var i = start; i < end; i++)
            {
                if (!children[i].IsVisible) continue;
                used += _length[i];
                shown++;
            }
            if (shown > 1) used += _spacing * (shown - 1);
            var (lead, between) = Distribute(MathF.Max(0, main - used), shown);
            var position = mainStart + lead;
            var first = true;
            for (var i = start; i < end; i++)
            {
                var child = children[i];
                if (!child.IsVisible)
                {
                    child.Arrange(Slot(horizontal, position, lineTop, 0, 0));
                    continue;
                }
                // Each step added on its own, in order: edges are rounded to device pixels, and a sum taken in another
                // order can round the other way.
                if (!first)
                {
                    position += _spacing;
                    position += between;
                }
                first = false;
                var alignment = horizontal ? child.VerticalAlignment : child.HorizontalAlignment;
                var (offset, extent) = (0f, lineCross);
                if (alignment == Alignment.Stretch && _alignItems != Alignment.Stretch)
                {
                    // Placed by the panel: at the size it asks for across, where the panel says.
                    var desired = horizontal ? child.DesiredSize.Height : child.DesiredSize.Width;
                    extent = MathF.Min(desired, lineCross);
                    offset = _alignItems switch
                    {
                        Alignment.Start => 0,
                        Alignment.End => lineCross - extent,
                        _ => (lineCross - extent) / 2,
                    };
                }
                child.Arrange(Slot(horizontal, position, lineTop + offset, _length[i], extent));
                position += _length[i];
            }
            lineTop += lineCross + _lineSpacing;
        }
    }

    private static Rect Slot(bool horizontal, float main, float cross, float length, float extent) =>
        horizontal ? new Rect(main, cross, length, extent) : new Rect(cross, main, extent, length);

    /// <summary>Where the room over goes by <see cref="Justify"/>: before the first child, and between each two.</summary>
    private (float Lead, float Between) Distribute(float free, int shown)
    {
        if (free <= 0 || shown == 0) return (0, 0);
        return _justify switch
        {
            FlexJustify.Center => (free / 2, 0),
            FlexJustify.End => (free, 0),
            FlexJustify.SpaceBetween => shown > 1 ? (0, free / (shown - 1)) : (0, 0),
            FlexJustify.SpaceAround => (free / shown / 2, free / shown),
            FlexJustify.SpaceEvenly => (free / (shown + 1), free / (shown + 1)),
            _ => (0, 0),
        };
    }

    /// <summary>
    /// Breaks the children into lines for <paramref name="main"/> room along them and <paramref name="cross"/> across,
    /// gives each child its length on its line (<see cref="_length"/>), measures it at that length, and finds how tall
    /// each line is. Measuring finds what each child asks for first; arranging in the room it was measured in keeps
    /// what measuring found, and in other room along the lines starts from what the children asked for then.
    /// </summary>
    /// <remarks>
    /// Arranging measures again only the children whose lengths along the line change (text wraps at the width it
    /// gets), and in the room across the panel was measured in, not the room it is arranged in: a slot differs from
    /// the room offered by its rounding to device pixels, or is the size the panel asked for when it is aligned, and
    /// measuring in it would change what children ask for without changing the lengths they get, which came from
    /// measuring (as WPF's panels, a stack's children keep the sizes they asked for whatever slot the stack is placed
    /// in).
    /// </remarks>
    private void Lay(float main, float cross, bool measuring)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var children = Children;
        var count = children.Length;
        EnsureCapacity(count);
        if (measuring)
        {
            _measuredCross = cross;
            // Each child's length to start from: what it asks for with unlimited room along the line.
            for (var i = 0; i < count; i++)
            {
                var child = children[i];
                child.Measure(Size(horizontal, float.PositiveInfinity, cross));
                _basis[i] = child.IsVisible ? Main(horizontal, child.DesiredSize) : 0;
            }
        }
        else if (main.Equals(_laidMain))
        {
            return;
        }
        else
        {
            cross = _measuredCross;
        }
        _laidMain = main;
        var bounded = float.IsFinite(main);

        // Lines: as many children as fit, each line at least one; hidden children go with the line they follow.
        _lines = 0;
        var used = 0f;
        var onLine = 0;
        for (var i = 0; i < count; i++)
        {
            if (!children[i].IsVisible) continue;
            var next = used + (onLine > 0 ? _spacing : 0) + _basis[i];
            if (_wrap && bounded && onLine > 0 && next > main + Epsilon)
            {
                StartLine(i);
                used = _basis[i];
                onLine = 1;
                continue;
            }
            if (_lines == 0) StartLine(0);
            used = next;
            onLine++;
        }
        if (_lines == 0) StartLine(0);

        for (var line = 0; line < _lines; line++)
        {
            var (start, end) = LineRange(line);
            Resolve(start, end, main, cross, bounded);
            var lineCross = 0f;
            for (var i = start; i < end; i++)
            {
                var child = children[i];
                // At its length, so that text wraps at the width it gets; one that kept the length it asked for is
                // measured as it was then, which costs nothing.
                child.Measure(Size(horizontal, _length[i] == _basis[i] ? float.PositiveInfinity : _length[i], cross));
                if (child.IsVisible) lineCross = MathF.Max(lineCross, Cross(horizontal, child.DesiredSize));
            }
            _lineCross[line] = lineCross;
        }
    }

    private void StartLine(int first)
    {
        if (_lines == _lineStart.Length)
        {
            var size = Math.Max(4, _lineStart.Length * 2);
            Array.Resize(ref _lineStart, size);
            Array.Resize(ref _lineCross, size);
        }
        _lineStart[_lines++] = first;
    }

    /// <summary>
    /// Gives the children in [start, end) their lengths on a line with <paramref name="main"/> room: what they ask
    /// for, grown or shrunk by their factors to fill it (CSS's resolving of flexible lengths, freezing a child at its
    /// limit when it reaches one and sharing out the rest again).
    /// </summary>
    private void Resolve(int start, int end, float main, float cross, bool bounded)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var children = Children;
        var gaps = 0f;
        var asked = 0f;
        var shown = 0;
        for (var i = start; i < end; i++)
        {
            _length[i] = _basis[i];
            if (!children[i].IsVisible) continue;
            asked += _basis[i];
            shown++;
        }
        if (shown > 1) gaps = _spacing * (shown - 1);
        if (!bounded) return;
        var growing = asked + gaps < main;
        if (MathF.Abs(main - asked - gaps) <= Epsilon) return;

        var any = false;
        for (var i = start; i < end; i++)
        {
            var child = children[i];
            var item = _items[i];
            var flexes = child.IsVisible && (growing ? item.Grow > 0 : item.Shrink > 0);
            _frozen[i] = !flexes;
            if (!flexes) continue;
            any = true;
            var (min, max) = child.LengthLimits(horizontal);
            if (!growing)
            {
                // No shorter than the least it can be: what it asks for with no room along the line, words kept whole.
                child.MeasureLeast(Size(horizontal, 0, cross));
                var least = Main(horizontal, child.WantedSizeWithMargin);
                min = MathF.Max(min, MathF.Min(least, _basis[i]));
            }
            _min[i] = min;
            _max[i] = MathF.Max(min, max);
        }
        if (!any) return;

        while (true)
        {
            // The room over (or short), with frozen children at their lengths and the others at what they asked for.
            var free = main - gaps;
            var factors = 0f;
            for (var i = start; i < end; i++)
            {
                if (!children[i].IsVisible) continue;
                if (_frozen[i])
                {
                    free -= _length[i];
                    continue;
                }
                free -= _basis[i];
                factors += growing ? _items[i].Grow : _items[i].Shrink * _basis[i];
            }
            if (factors <= 0) break;
            // Factors that add up to less than one take only that part of the room (as CSS has it).
            if (growing && factors < 1) free *= factors;

            var violation = 0f;
            for (var i = start; i < end; i++)
            {
                if (_frozen[i]) continue;
                var share = growing ? _items[i].Grow : _items[i].Shrink * _basis[i];
                var target = _basis[i] + (free * share / factors);
                var clamped = Math.Clamp(target, _min[i], _max[i]);
                violation += clamped - target;
                _length[i] = clamped;
            }

            // Freeze those held at a limit in the direction the lengths went past them (all, if none did), and share
            // out the rest again.
            var done = true;
            for (var i = start; i < end; i++)
            {
                if (_frozen[i]) continue;
                var atMin = _length[i] <= _min[i] && violation > Epsilon;
                var atMax = _length[i] >= _max[i] && violation < -Epsilon;
                if (MathF.Abs(violation) <= Epsilon || atMin || atMax) _frozen[i] = true;
                else done = false;
            }
            if (done) break;
        }
    }

    private (int Start, int End) LineRange(int line) =>
        (_lineStart[line], line + 1 < _lines ? _lineStart[line + 1] : ChildCount);

    private void EnsureCapacity(int count)
    {
        if (_basis.Length >= count) return;
        var size = Math.Max(count, Math.Max(4, _basis.Length * 2));
        Array.Resize(ref _basis, size);
        Array.Resize(ref _min, size);
        Array.Resize(ref _max, size);
        Array.Resize(ref _length, size);
        Array.Resize(ref _frozen, size);
    }

    private static Size Size(bool horizontal, float main, float cross) => horizontal ? new Size(main, cross) : new Size(cross, main);

    private static float Main(bool horizontal, Size size) => horizontal ? size.Width : size.Height;

    private static float Cross(bool horizontal, Size size) => horizontal ? size.Height : size.Width;

    private static void CheckSpacing(float value)
    {
        if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Spacing is zero or more, and finite.");
    }

    private static void CheckFactor(float value)
    {
        if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A factor is zero or more, and finite.");
    }

    // Lengths within this of each other are the same: what children ask for is on device pixels, sums of them aren't
    // exactly.
    private const float Epsilon = 1e-3f;

    private record struct Item(float Grow, float Shrink);

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Orientation", Orientation.ToString());
        details.Add("Wrap", ElementDetails.Bool(Wrap));
        details.Add("Justify", Justify.ToString());
        details.Add("AlignItems", AlignItems.ToString());
        details.Add("Spacing", ElementDetails.Number(Spacing));
        if (Wrap) details.Add("LineSpacing", ElementDetails.Number(LineSpacing));
    }
}

/// <summary>
/// Empty room that, in a <see cref="Flex"/>, grows into what is left on its line (its grow factor is 1), pushing the
/// children after it to the far end: a toolbar's buttons on the right, a card's footer at its bottom. It takes no
/// room of its own, and outside a flex panel only what its own size says.
/// </summary>
public class Spacer : Element
{
    protected override Size MeasureOverride(Size available) => default;
}
