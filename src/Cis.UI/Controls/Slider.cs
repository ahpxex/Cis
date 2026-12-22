using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A number the user sets by sliding a thumb along a track, between <see cref="Minimum"/> and <see cref="Maximum"/>,
/// in steps of <see cref="Step"/> (or continuously). The pointer drags the thumb, or a press on the track moves it
/// there and drags on; with focus the arrow keys step it, Page Up and Page Down move it by a tenth of the range, and
/// Home and End take it to the ends. Assistive technology reads it as a slider with its number, read out by
/// <see cref="ValueText"/>, and steps it as the arrows do.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Value"/> always lies on the slider: setting it, or the bounds or the step, moves it onto the nearest
/// step within the bounds, as HTML's range input does (the last step at or below <see cref="Maximum"/> is as far as it
/// goes; a maximum below the minimum is the minimum). A value given that already lies on a step is kept exactly as
/// given; one worked out from the pointer is rounded to the decimals of the step and the minimum, so that steps of 0.1
/// give 0.3, not 0.30000000000000004.
/// </para>
/// <para>
/// The slider lays out across the width it is given (a default width where it is given no limit), its track centered
/// across its height. A pointer that a drag loses (taken by the system) puts the value back where the drag started.
/// </para>
/// </remarks>
public class Slider : Element
{
    /// <summary>The diameter of the thumb, in logical units.</summary>
    public const float ThumbSize = 18;

    /// <summary>The thickness of the track.</summary>
    public const float TrackThickness = 4;

    /// <summary>The height the slider asks for: the thumb, with room for its focus ring.</summary>
    public const float DefaultHeight = 22;

    /// <summary>The width the slider asks for where its parent sets no limit.</summary>
    public const float DefaultWidth = 160;

    private double _value;
    private double _minimum;
    private double _maximum = 1;
    private double _step;
    // The decimals that values worked out from the step keep, or -1 to keep them as they come.
    private int _decimals = -1;
    private Func<double, string>? _valueText;

    private bool _dragging;
    private long _pointerId;
    // Where on the thumb the pointer took it, from its center, and the value the drag started from.
    private float _grabOffset;
    private double _dragStartValue;

    public Slider()
    {
        Focusable = true;
    }

    /// <summary>The number, on a step between <see cref="Minimum"/> and <see cref="Maximum"/>.</summary>
    /// <exception cref="ArgumentException">The value is not a number.</exception>
    public double Value
    {
        get => _value;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentException("A slider's value must be a number.", nameof(value));
            SetValue(Coerce(value, computed: false));
        }
    }

    /// <summary>The least value.</summary>
    /// <exception cref="ArgumentException">The bound is not a finite number.</exception>
    public double Minimum
    {
        get => _minimum;
        set
        {
            if (!double.IsFinite(value)) throw new ArgumentException("A slider's bounds must be finite numbers.", nameof(value));
            if (_minimum == value) return;
            _minimum = value;
            OnRangeChanged();
        }
    }

    /// <summary>The greatest value; below <see cref="Minimum"/>, it is the minimum.</summary>
    /// <exception cref="ArgumentException">The bound is not a finite number.</exception>
    public double Maximum
    {
        get => _maximum;
        set
        {
            if (!double.IsFinite(value)) throw new ArgumentException("A slider's bounds must be finite numbers.", nameof(value));
            if (_maximum == value) return;
            _maximum = value;
            OnRangeChanged();
        }
    }

    /// <summary>
    /// The steps the value moves in, counted from <see cref="Minimum"/>; 0 (the default) for any value. The arrow keys
    /// move by a step, or by a hundredth of the range without one.
    /// </summary>
    /// <exception cref="ArgumentException">The step is negative or not a finite number.</exception>
    public double Step
    {
        get => _step;
        set
        {
            if (!double.IsFinite(value) || value < 0) throw new ArgumentException("A slider's step must be 0 or a positive finite number.", nameof(value));
            if (_step == value) return;
            _step = value;
            OnRangeChanged();
        }
    }

    /// <summary>
    /// How assistive technology reads the value out ("16 pt", "75%"); null (the default) for the number as written in
    /// the current culture, to the decimals of the step (or of a hundredth of the range without one).
    /// </summary>
    public Func<double, string>? ValueText
    {
        get => _valueText;
        set
        {
            if (ReferenceEquals(_valueText, value)) return;
            _valueText = value;
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }
    }

    /// <summary>Raised with the new value whenever <see cref="Value"/> changes, by the user or by the app.</summary>
    public event Action<double>? ValueChanged;

    /// <summary>Whether the user is dragging the thumb.</summary>
    public bool IsDragging => _dragging;

    /// <summary>The greatest value the thumb reaches: the last step at or below <see cref="Maximum"/>.</summary>
    public double EffectiveMaximum
    {
        get
        {
            var maximum = Math.Max(_minimum, _maximum);
            if (_step <= 0) return maximum;
            var last = RoundToDecimals(_minimum + (Math.Floor(((maximum - _minimum) / _step) + 1e-9) * _step));
            // Rounding gives back what it was given at the ends; the bounds hold whatever a step's sum came to.
            return Math.Clamp(last, _minimum, maximum);
        }
    }

    /// <summary>How far the arrow keys move the value.</summary>
    public double SmallChange => _step > 0 ? _step : (EffectiveMaximum - _minimum) / 100;

    /// <summary>How far Page Up and Page Down move the value: a tenth of the range, in whole steps.</summary>
    public double LargeChange
    {
        get
        {
            var tenth = (EffectiveMaximum - _minimum) / 10;
            return _step > 0 ? _step * Math.Max(1, Math.Round(tenth / _step)) : tenth;
        }
    }

    private void OnRangeChanged()
    {
        _decimals = Decimals(_step, _minimum);
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
        // The value moves onto the new range; told only if it moved.
        SetValue(Coerce(_value, computed: false));
    }

    private void SetValue(double value)
    {
        if (_value == value) return;
        _value = value;
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
        ValueChanged?.Invoke(value);
    }

    /// <summary>The value on the slider nearest <paramref name="value"/> (see the remarks).</summary>
    private double Coerce(double value, bool computed)
    {
        var maximum = EffectiveMaximum;
        value = Math.Clamp(value, _minimum, maximum);
        if (_step > 0)
        {
            var steps = (value - _minimum) / _step;
            var nearest = Math.Round(steps);
            // A value already on a step stays as given.
            if (computed || Math.Abs(steps - nearest) > 1e-9) value = Math.Clamp(RoundToDecimals(_minimum + (nearest * _step)), _minimum, maximum);
        }
        else if (computed)
        {
            value = RoundToDecimals(value);
        }
        return value;
    }

    private double RoundToDecimals(double value) => _decimals >= 0 ? Math.Round(value, _decimals) : value;

    /// <summary>
    /// The decimals of a step and a minimum as written (0.25 has two, 1E-05 five), which sums of them keep; -1 with no
    /// step, or with more decimals than a double rounds to.
    /// </summary>
    /// <remarks>
    /// As written means in the shortest form that reads back as the same double, so rounding the minimum itself to
    /// these decimals gives it back unchanged: the values worked out never fall outside the bounds.
    /// </remarks>
    private static int Decimals(double step, double minimum)
    {
        if (step <= 0) return -1;
        var decimals = Math.Max(DecimalsOf(step), DecimalsOf(minimum));
        return decimals > 15 ? -1 : decimals;

        static int DecimalsOf(double value)
        {
            var written = value.ToString("R", CultureInfo.InvariantCulture);
            var exponentAt = written.IndexOf('E', StringComparison.Ordinal);
            var mantissa = exponentAt < 0 ? written : written[..exponentAt];
            var point = mantissa.IndexOf('.', StringComparison.Ordinal);
            var decimals = point < 0 ? 0 : mantissa.Length - point - 1;
            if (exponentAt >= 0) decimals -= int.Parse(written.AsSpan(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            return Math.Max(0, decimals);
        }
    }

    /// <summary>Moves the value by <paramref name="change"/>, as the user does.</summary>
    private void MoveBy(double change) => SetValue(Coerce(_value + change, computed: true));

    private void MoveTo(double value) => SetValue(Coerce(value, computed: true));

    // ---- layout and drawing -----------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available) =>
        new(float.IsFinite(available.Width) ? available.Width : DefaultWidth, DefaultHeight);

    /// <summary>Where the thumb's center travels, in the slider's coordinates: from <c>Start</c> to <c>Start + Length</c>.</summary>
    private protected (float Start, float Length, float CenterY) Track()
    {
        var content = ContentBounds;
        var start = content.X + (ThumbSize / 2);
        return (start, MathF.Max(0, content.Width - ThumbSize), content.Y + (content.Height / 2));
    }

    private float Fraction()
    {
        var range = EffectiveMaximum - _minimum;
        return range <= 0 ? 0 : (float)Math.Clamp((_value - _minimum) / range, 0, 1);
    }

    private protected float ThumbCenterX()
    {
        var (start, length, _) = Track();
        return start + (Fraction() * length);
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var enabled = IsEffectivelyEnabled;
        var (start, length, centerY) = Track();
        var trackRadius = new CornerRadius(TrackThickness / 2);
        var track = new Rect(start - (ThumbSize / 2), MathF.Round(centerY - (TrackThickness / 2)), length + ThumbSize, TrackThickness);
        context.FillRectangle(track, theme.Border, trackRadius);
        var thumbX = ThumbCenterX();
        var filled = new Rect(track.X, track.Y, thumbX - track.X, TrackThickness);
        if (filled.Width > 0) context.FillRectangle(filled, enabled ? theme.Accent : theme.Disabled(theme.Accent), trackRadius);

        var center = new Point(thumbX, MathF.Round(centerY));
        const float Radius = ThumbSize / 2;
        var thumb = new Rect(center.X - Radius, center.Y - Radius, ThumbSize, ThumbSize);
        if (enabled) context.DrawBoxShadow(thumb, new CornerRadius(Radius), new BoxShadow(new Color(0, 0, 0, 0.22f), 0, 1, 3), outsideOnly: true);
        // Opaque even while disabled, as it covers the track; tinted under the pointer and while dragged.
        context.FillCircle(center, Radius, theme.ControlFill);
        if (enabled && (_dragging || IsPointerOver)) context.FillCircle(center, Radius, _dragging ? theme.ControlFillPressed : theme.ControlFillHover);
        context.DrawCircleOutline(center, Radius - 0.5f, 1, enabled ? theme.ControlBorder : theme.Border);
        if (IsFocusVisible) context.DrawFocusRing(theme, center, Radius);
    }

    // ---- input ------------------------------------------------------------------------------------------------

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    /// <summary>A finger dragged across moves the value; one dragged up or down scrolls what the slider is in.</summary>
    private protected override TouchDrags DefaultTouchDrags => TouchDrags.Horizontal;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _dragging) return;
        e.Capture(this);
        _dragging = true;
        _pointerId = e.PointerId;
        _dragStartValue = _value;
        var x = e.GetPosition(this).X;
        var thumbX = ThumbCenterX();
        // On the thumb, it is taken where it was pressed; on the track, it jumps under the pointer.
        _grabOffset = MathF.Abs(x - thumbX) <= ThumbSize / 2 ? x - thumbX : 0;
        InvalidateVisual();
        DragTo(x);
        e.Handled = true;
    }

    protected internal override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!_dragging || e.PointerId != _pointerId) return;
        DragTo(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected internal override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_dragging || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
        DragTo(e.GetPosition(this).X);
        _dragging = false;
        InvalidateVisual();
        e.Handled = true;
    }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        base.OnPointerCancel(e);
        if (!_dragging || e.PointerId != _pointerId) return;
        _dragging = false;
        InvalidateVisual();
        MoveTo(_dragStartValue);
    }

    protected override void OnDetached()
    {
        // A drag can't outlive the window it was in.
        if (_dragging)
        {
            _dragging = false;
            InvalidateVisual();
        }
        base.OnDetached();
    }

    private void DragTo(float x)
    {
        var (start, length, _) = Track();
        if (length <= 0) return;
        var fraction = Math.Clamp((x - _grabOffset - start) / length, 0, 1);
        MoveTo(_minimum + (fraction * (EffectiveMaximum - _minimum)));
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Modifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.ArrowRight or Key.ArrowUp:
                MoveBy(SmallChange);
                break;
            case Key.ArrowLeft or Key.ArrowDown:
                MoveBy(-SmallChange);
                break;
            case Key.PageUp:
                MoveBy(LargeChange);
                break;
            case Key.PageDown:
                MoveBy(-LargeChange);
                break;
            case Key.Home:
                MoveTo(_minimum);
                break;
            case Key.End:
                MoveTo(EffectiveMaximum);
                break;
            default:
                return;
        }
        // Handled even at an end, so that the scrolling area around the slider doesn't move instead.
        e.Handled = true;
    }

    // ---- accessibility ----------------------------------------------------------------------------------------

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Slider;

    protected internal override string? AccessibilityValue => _valueText is { } text ? text(_value) : FormatValue();

    /// <summary>
    /// The value as written in the current culture: to the decimals of the step, or without one to a hundredth of the
    /// range (0.42 of 0 to 1, 37 of 0 to 100), with no trailing zeros.
    /// </summary>
    private string FormatValue()
    {
        var decimals = _decimals;
        if (decimals < 0)
        {
            var hundredth = (EffectiveMaximum - _minimum) / 100;
            decimals = hundredth > 0 ? Math.Clamp((int)Math.Ceiling(-Math.Log10(hundredth) - 1e-9), 0, 15) : 0;
        }
        return Math.Round(_value, decimals).ToString(CultureInfo.CurrentCulture);
    }

    protected internal override AccessibilityRange? AccessibilityRange =>
        new(_value, _minimum, EffectiveMaximum) { SmallChange = SmallChange, LargeChange = LargeChange };

    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        AccessibilityActions.Increment | AccessibilityActions.Decrement | AccessibilityActions.SetValue;

    /// <summary>Moves to the number as dragging there would: within the bounds, on a step.</summary>
    protected internal override bool OnAccessibilitySetValue(double value)
    {
        MoveTo(value);
        return true;
    }

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        switch (action)
        {
            case AccessibilityActions.Increment:
                MoveBy(SmallChange);
                return true;
            case AccessibilityActions.Decrement:
                MoveBy(-SmallChange);
                return true;
            default:
                return false;
        }
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Value", ElementDetails.Number(Value));
        details.Add("Minimum", ElementDetails.Number(Minimum));
        details.Add("Maximum", ElementDetails.Number(Maximum));
        details.Add("Step", ElementDetails.Number(Step));
        details.Add("Dragging", ElementDetails.Bool(IsDragging));
    }
}
