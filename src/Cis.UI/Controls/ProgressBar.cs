using System.Globalization;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A bar showing how far along a piece of work is, filled from the start by <see cref="Value"/>, a fraction from 0 to 1;
/// or, while <see cref="IsIndeterminate"/> (nobody knows yet how long the work will take), a stretch of the accent
/// sweeping along it again and again. Assistive technology reads it as a progress indicator with its fraction (read out
/// by <see cref="ValueText"/>), or as a busy indicator while indeterminate. Give it an
/// <see cref="Element.AccessibilityLabel"/> saying what the work is.
/// </summary>
/// <remarks>
/// The sweep keeps time with the frames' target time, the same on every display, and asks for frames only while the
/// bar is drawn (see <see cref="Element.IsAnimating"/>): a bar hidden, scrolled out of view or in a hidden window costs
/// nothing. The bar lays out across the width it is given (a default width where it is given no limit), the track
/// centered across its height.
/// </remarks>
public class ProgressBar : Element
{
    /// <summary>The thickness of the track.</summary>
    public const float TrackThickness = 6;

    /// <summary>The width the bar asks for where its parent sets no limit.</summary>
    public const float DefaultWidth = 160;

    /// <summary>How long the sweep takes to cross the bar.</summary>
    public static readonly TimeSpan SweepPeriod = TimeSpan.FromSeconds(1.5);

    /// <summary>How much of the bar the sweeping stretch covers.</summary>
    public const float SweepFraction = 0.3f;

    private double _value;
    private bool _isIndeterminate;
    private Func<double, string>? _valueText;
    // Where the sweep is, from 0 (just before the start) to 1 (just past the end).
    private float _sweep;

    /// <summary>How far along the work is, from 0 to 1; values outside are taken as the nearest end.</summary>
    /// <exception cref="ArgumentException">The value is not a number.</exception>
    public double Value
    {
        get => _value;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentException("A progress bar's value must be a number.", nameof(value));
            value = Math.Clamp(value, 0, 1);
            if (_value == value) return;
            _value = value;
            if (_isIndeterminate) return;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.Value);
        }
    }

    /// <summary>
    /// Whether nobody knows yet how far along the work is: the bar sweeps instead of showing <see cref="Value"/>, and
    /// assistive technology reads it as busy.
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

    protected override Size MeasureOverride(Size available) =>
        new(float.IsFinite(available.Width) ? available.Width : DefaultWidth, TrackThickness);

    protected override void OnAnimationFrame(in FrameTiming timing)
    {
        var sweep = (float)((double)(timing.TargetTime.Ticks % SweepPeriod.Ticks) / SweepPeriod.Ticks);
        if (sweep == _sweep) return;
        _sweep = sweep;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var content = ContentBounds;
        var track = new Rect(content.X, MathF.Round(content.Y + ((content.Height - TrackThickness) / 2)), content.Width, TrackThickness);
        if (track.Width <= 0) return;
        var radius = new CornerRadius(TrackThickness / 2);
        context.FillRectangle(track, theme.Border, radius);
        Brush fill = IsEffectivelyEnabled ? theme.Accent : theme.DisabledForeground;
        if (_isIndeterminate)
        {
            // The stretch enters at the start and leaves at the end, cut by the track's rounded ends.
            var length = track.Width * SweepFraction;
            var x = track.X - length + (_sweep * (track.Width + length));
            using (context.PushClip(track, radius))
            {
                context.FillRectangle(new Rect(x, track.Y, length, TrackThickness), fill, radius);
            }
            return;
        }
        var filled = track.Width * (float)_value;
        if (filled <= 0) return;
        // A sliver less wide than the track is thick is cut by the rounded start, not drawn as a wider pill.
        using (context.PushClip(track, radius))
        {
            context.FillRectangle(new Rect(track.X, track.Y, filled, TrackThickness), fill, radius);
        }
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
