using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Two panes side by side (or one above the other, <see cref="Orientation"/>) and a divider between them that the user
/// drags to share the room: a sidebar beside a document, a tree beside the details of what is chosen in it. The divider
/// is a line, with a wider band around it that takes the pointer (the pointer shows the resize arrows there); with
/// focus, the arrow keys move it and Home and End take it to its ends. Assistive technology reads it as a splitter whose
/// value is the first pane's length, and moves it as the arrows do; label it with the split view's
/// <see cref="Element.AccessibilityLabel"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Position"/> is the first pane's length along the split, in logical units, and the second pane takes what is
/// left past the divider; or, with <see cref="FixedPane"/> set to <see cref="SplitPane.Second"/>, the other way round, so
/// the second pane keeps its length as the split view grows and shrinks (a drawer under a document). Laid out, the position is kept within <see cref="MinFirst"/> from the start and
/// <see cref="MinSecond"/> from the end (the first pane's least length wins when there isn't room for both, and the
/// divider never goes past the end, so a split view shorter than that shows only the start of its first pane), without
/// changing <see cref="Position"/>: a window made narrow and wide again puts the divider back where it was. NaN (the
/// default) splits the room in half.
/// </para>
/// <para>
/// The panes are <see cref="First"/> and <see cref="Second"/>, either of which may be missing (its room stays empty).
/// Measured with room along the split, each pane is given its length; with unlimited room (a split view in a scroll view
/// across), each asks for its own and the split view for both and the divider.
/// </para>
/// </remarks>
public class SplitView : Element
{
    /// <summary>The thickness of the divider's line, in logical units: the room between the panes.</summary>
    public const float DividerThickness = 1;

    /// <summary>How wide the band around the divider's line is that takes the pointer, in logical units.</summary>
    public const float GripWidth = 9;

    /// <summary>How far the arrow keys and assistive technology move the divider, in logical units.</summary>
    public const float KeyStep = 10;

    private readonly SplitViewDivider _divider;
    private Element? _first;
    private Element? _second;
    private Orientation _orientation = Orientation.Horizontal;
    private float _position = float.NaN;
    private SplitPane _fixedPane;
    private float _minFirst;
    private float _minSecond;
    // The length along the split, as last arranged (0 before): what the position is kept within, and read out.
    private float _length;

    public SplitView()
    {
        _divider = new SplitViewDivider(this);
        AddChild(_divider);
        UpdateDividerCursor();
    }

    /// <summary>The first pane: left (or top). Setting another removes the one before, without disposing it.</summary>
    public Element? First
    {
        get => _first;
        set
        {
            if (ReferenceEquals(_first, value)) return;
            if (_first is { } old) RemoveChild(old);
            _first = value;
            if (value is not null) InsertChild(0, value);
        }
    }

    /// <summary>The second pane: right (or bottom). Setting another removes the one before, without disposing it.</summary>
    public Element? Second
    {
        get => _second;
        set
        {
            if (ReferenceEquals(_second, value)) return;
            if (_second is { } old) RemoveChild(old);
            _second = value;
            // Before the divider, which is drawn over the panes' edges and takes the pointer there.
            if (value is not null) InsertChild(_first is null ? 0 : 1, value);
        }
    }

    /// <summary>Side by side (<see cref="Orientation.Horizontal"/>, the default) or one above the other.</summary>
    public Orientation Orientation
    {
        get => _orientation;
        set
        {
            if (_orientation == value) return;
            _orientation = value;
            UpdateDividerCursor();
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// The length along the split of the pane <see cref="FixedPane"/> names (the first, by default), in logical units,
    /// as the user or the app last set it; NaN (the default) for half the room. Where the divider is, within the bounds,
    /// is <see cref="EffectivePosition"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The length is negative or infinite.</exception>
    public float Position
    {
        get => _position;
        set
        {
            if (!float.IsNaN(value) && !(value >= 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A split view's position is zero or more and finite, or NaN for half.");
            }
            if (_position.Equals(value)) return;
            _position = value;
            OnPositionChanged();
        }
    }

    /// <summary>
    /// Which pane <see cref="Position"/> is the length of, and so which keeps its length when the split view's length
    /// changes (its window resized), the other taking what is left: the first (the default) or the second.
    /// </summary>
    public SplitPane FixedPane
    {
        get => _fixedPane;
        set
        {
            if (_fixedPane == value) return;
            _fixedPane = value;
            InvalidateMeasure();
            NotifyDividerChanged();
        }
    }

    /// <summary>The least length of the first pane, in logical units.</summary>
    public float MinFirst
    {
        get => _minFirst;
        set => SetMinimum(ref _minFirst, value);
    }

    /// <summary>The least length of the second pane, in logical units.</summary>
    public float MinSecond
    {
        get => _minSecond;
        set => SetMinimum(ref _minSecond, value);
    }

    /// <summary>
    /// Where the divider is, as last laid out: the first pane's length, from <see cref="Position"/> kept within the bounds.
    /// </summary>
    public float EffectivePosition => PositionWithin(_length);

    /// <summary>Raised with the new position whenever <see cref="Position"/> changes, by the user or by the app.</summary>
    public event Action<float>? PositionChanged;

    /// <summary>Whether the user is dragging the divider.</summary>
    public bool IsDragging => _divider.IsDragging;

    /// <summary>
    /// Raised with true as the user starts dragging the divider, and with false as the drag ends: let go (after the
    /// last move), taken by the system (after the divider went back to where the drag started), or cut short by the
    /// split view leaving its window. Between the two, each <see cref="PositionChanged"/> is a step of the drag, for an
    /// app that treats a drag as one change (a drawer dragged shut that opens again as tall as it was before the drag).
    /// </summary>
    public event Action<bool>? DraggingChanged;

    internal void OnDraggingChanged(bool dragging) => DraggingChanged?.Invoke(dragging);

    private void SetMinimum(ref float field, float value)
    {
        if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A least length is zero or more and finite.");
        if (field == value) return;
        field = value;
        InvalidateMeasure();
        NotifyDividerChanged();
    }

    /// <summary>
    /// Sets both least lengths from the layout of the element the split view is in, just before it measures or arranges
    /// the split view: laid out again, without telling what is above (which is being laid out), as a
    /// <see cref="Drawer"/> keeps its header in view.
    /// </summary>
    internal void SetLeastLengthsInLayout(float first, float second)
    {
        if (_minFirst == first && _minSecond == second) return;
        _minFirst = first;
        _minSecond = second;
        RemeasureNextTime();
        NotifyDividerChanged();
    }

    private void OnPositionChanged()
    {
        InvalidateMeasure();
        NotifyDividerChanged();
        PositionChanged?.Invoke(_position);
    }

    private void NotifyDividerChanged() => _divider.OnValueChanged();

    private void UpdateDividerCursor() =>
        _divider.Cursor = _orientation == Orientation.Horizontal ? PointerCursor.ResizeLeftRight : PointerCursor.ResizeUpDown;

    /// <summary>
    /// The greatest the first pane's length can be in <paramref name="length"/>: room left for the second, but never
    /// under its own least, nor past the end.
    /// </summary>
    private float MaximumWithin(float length) =>
        MathF.Min(MathF.Max(_minFirst, length - DividerThickness - _minSecond), MathF.Max(0, length - DividerThickness));

    /// <summary>The least the first pane's length can be in <paramref name="length"/>: its own least, where there is room for it.</summary>
    private float MinimumWithin(float length) => MathF.Min(_minFirst, MaximumWithin(length));

    private float PositionWithin(float length)
    {
        var wanted = float.IsNaN(_position) ? MathF.Max(0, MathF.Round((length - DividerThickness) / 2))
            : _fixedPane == SplitPane.First ? _position : length - DividerThickness - _position;
        return Math.Clamp(wanted, MinimumWithin(length), MaximumWithin(length));
    }

    /// <summary>
    /// Moves the divider as the user does: to make the first pane <paramref name="position"/> long, kept within the
    /// bounds; <see cref="Position"/> then says that of the pane it gives the length of.
    /// </summary>
    internal void MoveTo(float position)
    {
        var first = MathF.Round(Math.Clamp(position, MinimumWithin(_length), MaximumWithin(_length)));
        Position = _fixedPane == SplitPane.First ? first : MathF.Max(0, _length - DividerThickness - first);
    }

    internal float Length => _length;

    internal SplitViewDivider Divider => _divider;

    internal float Minimum => MinimumWithin(_length);

    internal float Maximum => MaximumWithin(_length);

    // The divider reads out the split view's label.
    private protected override void OnAccessibilityLabelChanged() => _divider.OnLabelChanged();

    protected override void OnChildRemoved(int index, Element child)
    {
        // A pane disposed by whatever owns it leaves its slot.
        if (ReferenceEquals(child, _first)) _first = null;
        else if (ReferenceEquals(child, _second)) _second = null;
        base.OnChildRemoved(index, child);
    }

    // ---- layout ----------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var along = horizontal ? available.Width : available.Height;
        var across = horizontal ? available.Height : available.Width;
        _divider.Measure(Size.Zero);
        if (!float.IsFinite(along))
        {
            // No room given along the split: each pane its own length.
            var firstSize = MeasurePane(_first, float.PositiveInfinity, across, horizontal);
            var secondSize = MeasurePane(_second, float.PositiveInfinity, across, horizontal);
            return Oriented(firstSize.Along + DividerThickness + secondSize.Along, MathF.Max(firstSize.Across, secondSize.Across), horizontal);
        }
        var position = PositionWithin(along);
        var first = MeasurePane(_first, position, across, horizontal);
        var second = MeasurePane(_second, MathF.Max(0, along - position - DividerThickness), across, horizontal);
        return Oriented(along, MathF.Max(first.Across, second.Across), horizontal);
    }

    private static (float Along, float Across) MeasurePane(Element? pane, float along, float across, bool horizontal)
    {
        if (pane is null) return (0, 0);
        pane.Measure(Oriented(along, across, horizontal));
        var size = pane.DesiredSize;
        return horizontal ? (size.Width, size.Height) : (size.Height, size.Width);
    }

    private static Size Oriented(float along, float across, bool horizontal) => horizontal ? new Size(along, across) : new Size(across, along);

    protected override void ArrangeOverride(Rect content)
    {
        var horizontal = _orientation == Orientation.Horizontal;
        var length = horizontal ? content.Width : content.Height;
        if (length != _length)
        {
            _length = length;
            NotifyDividerChanged();
        }
        var position = PositionWithin(length);
        var secondStart = position + DividerThickness;
        // The band that takes the pointer is centered on the line, but kept within the split view at its ends.
        var band = MathF.Min(GripWidth, length);
        var grip = Math.Clamp(position + (DividerThickness / 2) - (GripWidth / 2), 0, length - band);
        _divider.LineOffset = position - grip;
        if (horizontal)
        {
            _first?.Arrange(new Rect(content.X, content.Y, position, content.Height));
            _second?.Arrange(new Rect(content.X + secondStart, content.Y, MathF.Max(0, length - secondStart), content.Height));
            _divider.Arrange(new Rect(content.X + grip, content.Y, band, content.Height));
        }
        else
        {
            _first?.Arrange(new Rect(content.X, content.Y, content.Width, position));
            _second?.Arrange(new Rect(content.X, content.Y + secondStart, content.Width, MathF.Max(0, length - secondStart)));
            _divider.Arrange(new Rect(content.X, content.Y + grip, content.Width, band));
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Orientation", Orientation.ToString());
        details.Add("Position", float.IsNaN(Position) ? "half" : ElementDetails.Number(Position));
        details.Add("FixedPane", _fixedPane.ToString());
        details.Add("EffectivePosition", ElementDetails.Number(EffectivePosition));
        details.Add("MinFirst", ElementDetails.Number(MinFirst));
        details.Add("MinSecond", ElementDetails.Number(MinSecond));
        details.Add("Dragging", ElementDetails.Bool(IsDragging));
    }
}

/// <summary>
/// A split view's divider: the line between its panes, the band around it that the pointer drags, and the splitter
/// assistive technology reads. It belongs to its split view, which makes and lays it out.
/// </summary>
public sealed class SplitViewDivider : Element
{
    private readonly SplitView _view;
    private bool _dragging;
    private long _pointerId;
    // Where along the split the pointer took the divider, from its line, and the position the drag started from.
    private float _grabOffset;
    private float _dragStartPosition;
    // Where the line is in the band, along the split: its middle, but for at the split view's ends.
    private float _lineOffset = (SplitView.GripWidth - SplitView.DividerThickness) / 2;

    internal SplitViewDivider(SplitView view)
    {
        _view = view;
        Focusable = true;
        // Moving the divider leaves the keyboard where it was (in a pane); Tab still reaches it.
        FocusOnPress = false;
    }

    /// <summary>Whether the user is dragging it.</summary>
    public bool IsDragging => _dragging;

    private bool Horizontal => _view.Orientation == Orientation.Horizontal;

    /// <summary>A finger drags it across the split, as the mouse does, rather than scrolling what is around it.</summary>
    private protected override TouchDrags DefaultTouchDrags => Horizontal ? TouchDrags.Horizontal : TouchDrags.Vertical;

    internal float LineOffset
    {
        set
        {
            if (_lineOffset == value) return;
            _lineOffset = value;
            InvalidateVisual();
        }
    }

    internal void OnValueChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Value);

    internal void OnLabelChanged() => NotifyAccessibilityChanged(AccessibilityChanges.Label);

    protected override Size MeasureOverride(Size available) => Size.Zero;

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = ContentBounds;
        var line = Horizontal
            ? new Rect(bounds.X + _lineOffset, bounds.Y, SplitView.DividerThickness, bounds.Height)
            : new Rect(bounds.X, bounds.Y + _lineOffset, bounds.Width, SplitView.DividerThickness);
        context.FillRectangle(line, _dragging ? theme.Accent : theme.Border);
        if (IsFocusVisible)
        {
            // Centered on the line, within the band (at the split view's ends, beside the line).
            var width = theme.FocusRingWidth;
            if (Horizontal)
            {
                var x = Math.Clamp(line.X + (line.Width / 2) - (width / 2), bounds.X, MathF.Max(bounds.X, bounds.Right - width));
                context.FillRectangle(new Rect(x, line.Y, MathF.Min(width, bounds.Width), line.Height), theme.FocusRing);
            }
            else
            {
                var y = Math.Clamp(line.Y + (line.Height / 2) - (width / 2), bounds.Y, MathF.Max(bounds.Y, bounds.Bottom - width));
                context.FillRectangle(new Rect(line.X, y, line.Width, MathF.Min(width, bounds.Height)), theme.FocusRing);
            }
        }
    }

    // ---- input ------------------------------------------------------------------------------------------------

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    private float Along(PointerEventArgs e)
    {
        var point = e.GetPosition(_view);
        return Horizontal ? point.X - _view.ContentBounds.X : point.Y - _view.ContentBounds.Y;
    }

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _dragging) return;
        e.Capture(this);
        _dragging = true;
        _pointerId = e.PointerId;
        _dragStartPosition = _view.Position;
        _grabOffset = Along(e) - _view.EffectivePosition;
        InvalidateVisual();
        e.Handled = true;
        _view.OnDraggingChanged(true);
    }

    protected internal override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!_dragging || e.PointerId != _pointerId) return;
        _view.MoveTo(Along(e) - _grabOffset);
        e.Handled = true;
    }

    protected internal override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_dragging || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
        _view.MoveTo(Along(e) - _grabOffset);
        _dragging = false;
        InvalidateVisual();
        e.Handled = true;
        _view.OnDraggingChanged(false);
    }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        base.OnPointerCancel(e);
        if (!_dragging || e.PointerId != _pointerId) return;
        _dragging = false;
        InvalidateVisual();
        // A drag the system took puts the divider back.
        _view.Position = _dragStartPosition;
        _view.OnDraggingChanged(false);
    }

    protected override void OnDetached()
    {
        // A drag can't outlive the window it was in.
        if (_dragging)
        {
            _dragging = false;
            InvalidateVisual();
            _view.OnDraggingChanged(false);
        }
        base.OnDetached();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.ArrowRight or Key.ArrowDown:
                _view.MoveTo(_view.EffectivePosition + SplitView.KeyStep);
                break;
            case Key.ArrowLeft or Key.ArrowUp:
                _view.MoveTo(_view.EffectivePosition - SplitView.KeyStep);
                break;
            case Key.Home:
                _view.MoveTo(_view.Minimum);
                break;
            case Key.End:
                _view.MoveTo(_view.Maximum);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ---- accessibility ----------------------------------------------------------------------------------------

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Splitter;

    /// <summary>What the split view is labeled as: the divider is the part of it assistive technology reads.</summary>
    protected internal override string? DefaultAccessibilityLabel => _view.AccessibilityLabel;

    protected internal override string? AccessibilityValue =>
        MathF.Round(_view.EffectivePosition).ToString(CultureInfo.CurrentCulture);

    protected internal override AccessibilityRange? AccessibilityRange =>
        new(MathF.Round(_view.EffectivePosition), _view.Minimum, MathF.Round(_view.Maximum)) { SmallChange = SplitView.KeyStep };

    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue;

    /// <summary>Moves the divider so the first pane is the number long, within the panes' bounds, as dragging does.</summary>
    protected internal override bool OnAccessibilitySetValue(double value)
    {
        _view.MoveTo((float)value);
        return true;
    }

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        switch (action)
        {
            case AccessibilityActions.Increment:
                _view.MoveTo(_view.EffectivePosition + SplitView.KeyStep);
                return true;
            case AccessibilityActions.Decrement:
                _view.MoveTo(_view.EffectivePosition - SplitView.KeyStep);
                return true;
            default:
                return false;
        }
    }

    internal override void AddDetails(ElementDetails details) => details.Add("Dragging", ElementDetails.Bool(IsDragging));
}

/// <summary>A pane of a <see cref="SplitView"/>.</summary>
public enum SplitPane : byte
{
    /// <summary>The first: left, or top.</summary>
    First,

    /// <summary>The second: right, or bottom.</summary>
    Second,
}
