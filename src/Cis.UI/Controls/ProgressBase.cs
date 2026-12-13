using System.Globalization;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// What every control showing how far along a piece of work is shares (<see cref="ProgressBar"/>,
/// <see cref="ProgressRing"/>): <see cref="Value"/>, a fraction from 0 to 1, or, while <see cref="IsIndeterminate"/>
/// (nobody knows yet how long the work will take), a motion that goes on until it is known. Assistive technology reads
/// it as a progress indicator with its fraction (read out by <see cref="ValueText"/>), or as a busy indicator while
/// indeterminate. Give it an <see cref="Element.AccessibilityLabel"/> saying what the work is.
/// </summary>
/// <remarks>
/// The motion keeps time with the frames' target time (<see cref="AnimationTime"/>), the same on every display, and asks
/// for frames only while the control is drawn (see <see cref="Element.IsAnimating"/>): one hidden, scrolled out of view
/// or in a hidden window costs nothing.
/// </remarks>
public abstract class ProgressBase : Element
{
    private double _value;
    private bool _isIndeterminate;
    private Func<double, string>? _valueText;

    /// <summary>How far along the work is, from 0 to 1; values outside are taken as the nearest end.</summary>
    /// <exception cref="ArgumentException">The value is not a number.</exception>
    public double Value
    {
        get => _value;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentException("A progress indicator's value must be a number.", nameof(value));
            value = Math.Clamp(value, 0, 1);
            if (_value == value) return;
            _value = value;
            if (_isIndeterminate) return;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }
    }

    /// <summary>
    /// Whether nobody knows yet how far along the work is: the control moves instead of showing <see cref="Value"/>,
    /// and assistive technology reads it as busy.
    /// </summary>
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set
        {
            if (_isIndeterminate == value) return;
            _isIndeterminate = value;
            IsAnimating = value;
            InvalidateVisual();
            // It reads as another kind of node: the one standing for it ends.
            Window?.OnAccessibilityExposureChanged(this);
        }
    }

    /// <summary>
    /// How assistive technology reads the fraction out ("3 of 10 files"); null (the default) for a percentage in the
    /// current culture.
    /// </summary>
    public Func<double, string>? ValueText
    {
        get => _valueText;
        set
        {
            if (ReferenceEquals(_valueText, value)) return;
            _valueText = value;
            if (!_isIndeterminate) NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }
    }

    /// <summary>The target time of the frame being drawn while indeterminate, which the motion keeps time with.</summary>
    protected TimeSpan AnimationTime { get; private set; }

    /// <summary>Where <paramref name="period"/> has got to at <see cref="AnimationTime"/>: from 0 to just under 1.</summary>
    protected float Phase(TimeSpan period) => (float)((double)(AnimationTime.Ticks % period.Ticks) / period.Ticks);

    protected override void OnAnimationFrame(in FrameTiming timing)
    {
        if (timing.TargetTime == AnimationTime) return;
        AnimationTime = timing.TargetTime;
        InvalidateVisual();
    }

    // ---- accessibility ----------------------------------------------------------------------------------------

    protected internal override AccessibilityRole? DefaultAccessibilityRole =>
        _isIndeterminate ? Platform.AccessibilityRole.BusyIndicator : Platform.AccessibilityRole.ProgressIndicator;

    protected internal override string? AccessibilityValue =>
        _isIndeterminate ? null : _valueText is { } text ? text(_value) : _value.ToString("P0", CultureInfo.CurrentCulture);

    protected internal override AccessibilityRange? AccessibilityRange => _isIndeterminate ? null : new(_value, 0, 1);

    internal override void AddDetails(ElementDetails details) =>
        details.Add("Value", IsIndeterminate ? "indeterminate" : ElementDetails.Number(Value));
}
