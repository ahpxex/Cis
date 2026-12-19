using System.Globalization;
using Cis.Graphics;
using Cis.Platform;
using Cis.Threading;

namespace Cis.UI;

/// <summary>
/// A text box for a number: it shows <see cref="Value"/> in the culture's digits and separators, with a stepper at
/// its trailing end whose halves step it up and down (held, they repeat). It is a <see cref="TextBox"/>: it takes
/// focus, shows the focus ring and reads as a text field.
/// </summary>
/// <remarks>
/// <para>
/// What is typed becomes the value when it is committed: Enter (which goes on as it does in any text box, so a dialog's
/// default button still takes it), or focus leaving. A number is kept within <see cref="Minimum"/> and
/// <see cref="Maximum"/> and rounded to <see cref="Decimals"/>; anything else typed is put back to the value, as
/// Escape puts back what was typed.
/// </para>
/// <para>
/// Up and Down step the value by <see cref="Step"/> (committing what was typed first), Page Up and Page Down by ten
/// steps. Assistive technology increments and decrements the field as those keys do.
/// </para>
/// </remarks>
public sealed class NumberBox : TextBox
{
    /// <summary>How wide the stepper is, in the box's trailing padding.</summary>
    private const float StepperWidth = 16;

    private const float Inset = 4;

    // How long a held half of the stepper waits before it repeats, and then between steps.
    private static readonly TimeSpan s_repeatDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan s_repeatInterval = TimeSpan.FromMilliseconds(60);

    private readonly Stepper _stepper;
    private double _value;
    private double _minimum = double.NegativeInfinity;
    private double _maximum = double.PositiveInfinity;
    private double _step = 1;
    private int _decimals;
    // Whether the box is putting the value's text in itself: not the user typing.
    private bool _showing;

    public NumberBox()
    {
        InputKind = TextInputKind.Number;
        _stepper = new Stepper(this);
        AddChild(_stepper);
        ShowValue();
    }

    /// <summary>The number. Set, it is kept within the bounds and rounded to <see cref="Decimals"/>, and the box shows it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a number.</exception>
    public double Value
    {
        get => _value;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A number box's value is a number.");
            SetValue(value);
        }
    }

    /// <summary>The least the value may be: no bound by default.</summary>
    public double Minimum
    {
        get => _minimum;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A bound is a number.");
            if (_minimum == value) return;
            _minimum = value;
            SetValue(_value);
            _stepper.OnStepsChanged();
        }
    }

    /// <summary>The most the value may be: no bound by default.</summary>
    public double Maximum
    {
        get => _maximum;
        set
        {
            if (double.IsNaN(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A bound is a number.");
            if (_maximum == value) return;
            _maximum = value;
            SetValue(_value);
            _stepper.OnStepsChanged();
        }
    }

    /// <summary>How far a step moves the value: 1 by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The step isn't more than zero and finite.</exception>
    public double Step
    {
        get => _step;
        set
        {
            if (!(value > 0 && double.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A step is more than zero and finite.");
            _step = value;
        }
    }

    /// <summary>How many digits it shows, and keeps, after the decimal separator: none by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The count is negative or more than 15.</exception>
    public int Decimals
    {
        get => _decimals;
        set
        {
            if (value is < 0 or > 15) throw new ArgumentOutOfRangeException(nameof(value), value, "A number box shows 0 to 15 decimals.");
            if (_decimals == value) return;
            _decimals = value;
            SetValue(_value, force: true);
        }
    }

    /// <summary>Raised with <see cref="Value"/> whenever it changes: committed, stepped, or set by the app.</summary>
    public event Action<double>? ValueChanged;

    /// <summary>Moves the value by <paramref name="steps"/> steps, committing what was typed first, within the bounds.</summary>
    public void StepBy(int steps)
    {
        if (IsReadOnly || !IsEffectivelyEnabled) return;
        Commit();
        SetValue(_value + (steps * _step));
    }

    private bool CanStep(int direction) =>
        !IsReadOnly && IsEffectivelyEnabled && (direction > 0 ? _value < _maximum : _value > _minimum);

    // The minimum wins over a maximum under it (the bounds set one at a time).
    private double Within(double value) => Math.Round(Math.Max(_minimum, Math.Min(value, _maximum)), _decimals, MidpointRounding.AwayFromZero);

    private void SetValue(double value, bool force = false)
    {
        var within = Within(value);
        var changed = within != _value;
        _value = within;
        // Shown again when it changed, or when what is shown isn't it (typed, or set to the same).
        if (changed || force || !ShowsValue()) ShowValue();
        _stepper.OnStepsChanged();
        if (!changed) return;
        NotifyAccessibilityChanged(AccessibilityChanges.Value);
        ValueChanged?.Invoke(within);
    }

    private string Format(double value) => value.ToString(s_formats[_decimals], CultureInfo.CurrentCulture);

    // "N0" to "N15": the culture's digits, group and decimal separators, and that many decimals.
    private static readonly string[] s_formats = [.. Enumerable.Range(0, 16).Select(static d => "N" + d.ToString(CultureInfo.InvariantCulture))];

    private bool ShowsValue() => TryParse(Text, out var shown) && shown == _value;

    private void ShowValue()
    {
        _showing = true;
        try
        {
            Text = Format(_value);
        }
        finally
        {
            _showing = false;
        }
    }

    private static bool TryParse(string text, out double value) =>
        double.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);

    /// <summary>Makes what was typed the value, if it is a number; otherwise puts back the value's text.</summary>
    public void Commit()
    {
        if (_showing) return;
        if (TryParse(Text, out var typed)) SetValue(typed, force: true);
        else ShowValue();
    }

    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Modifiers == KeyModifiers.None && !IsReadOnly)
        {
            var steps = e.Key switch
            {
                Key.ArrowUp => 1,
                Key.ArrowDown => -1,
                Key.PageUp => 10,
                Key.PageDown => -10,
                _ => 0,
            };
            if (steps != 0)
            {
                StepBy(steps);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter)
            {
                Commit();
            }
            else if (e.Key == Key.Escape && !ShowsValue())
            {
                // What was typed is put back; Escape with nothing typed goes on (a dialog closes).
                ShowValue();
                e.Handled = true;
                return;
            }
        }
        base.OnKeyDown(e);
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        Commit();
    }

    protected override Thickness DefaultPadding
    {
        get
        {
            var padding = base.DefaultPadding;
            return new Thickness(padding.Left, padding.Top, Inset + StepperWidth + 4, padding.Bottom);
        }
    }

    private protected override Rect TextClip
    {
        get
        {
            var clip = base.TextClip;
            return new Rect(clip.X, clip.Y, MathF.Max(0, Bounds.Width - Inset - StepperWidth - 2 - clip.X), clip.Height);
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var size = base.MeasureOverride(available);
        // The height it will be arranged at unless the box is given more than it asks for (which arranging measures it
        // for): the box's, its padding and border around the content, less the inset above and below.
        _stepper.Measure(new Size(StepperWidth, StepperHeight(size.Height + Chrome.Vertical)));
        return size;
    }

    protected override void ArrangeOverride(Rect content)
    {
        var stepper = StepperHeight(Bounds.Height);
        // Its chevrons fit the height it gets: measured for it (nothing, at the height measuring assumed).
        _stepper.Measure(new Size(StepperWidth, stepper));
        _stepper.Arrange(new Rect(Bounds.Width - Inset - StepperWidth, Inset, StepperWidth, stepper));
    }

    private static float StepperHeight(float boxHeight) => MathF.Max(0, boxHeight - (2 * Inset));

    protected internal override AccessibilityActions DefaultAccessibilityActions =>
        base.DefaultAccessibilityActions | (IsReadOnly ? AccessibilityActions.None : AccessibilityActions.Increment | AccessibilityActions.Decrement);

    protected internal override bool OnAccessibilityAction(AccessibilityActions action)
    {
        switch (action)
        {
            case AccessibilityActions.Increment when !IsReadOnly:
                StepBy(1);
                return true;
            case AccessibilityActions.Decrement when !IsReadOnly:
                StepBy(-1);
                return true;
            default:
                return base.OnAccessibilityAction(action);
        }
    }

    /// <summary>The text set becomes the value at once, as typing it and pressing Return would (or is put back if it isn't a number).</summary>
    protected internal override bool OnAccessibilitySetValue(string value)
    {
        if (!base.OnAccessibilitySetValue(value)) return false;
        Commit();
        return true;
    }

    internal override void AddDetails(ElementDetails details)
    {
        base.AddDetails(details);
        details.Add("Value", ElementDetails.Number((float)_value));
        if (!double.IsNegativeInfinity(_minimum)) details.Add("Minimum", ElementDetails.Number((float)_minimum));
        if (!double.IsPositiveInfinity(_maximum)) details.Add("Maximum", ElementDetails.Number((float)_maximum));
    }

    /// <summary>
    /// The stepper: an up and a down chevron, each half stepping the value as it is pressed and repeating while held;
    /// dimmed at its bound. Assistive technology steps the field itself, so it reads as nothing of its own.
    /// </summary>
    private sealed class Stepper : Element
    {
        /// <summary>The chevrons' size in a stepper tall enough for it; a shorter one has smaller chevrons.</summary>
        private const float ChevronSize = 12;

        /// <summary>How far the chevrons' boxes reach past the middle into each other's half, bringing the chevrons together.</summary>
        private const float Overlap = 1;

        private readonly NumberBox _box;
        private readonly Half _up;
        private readonly Half _down;
        private readonly Icon _upChevron = new() { Source = Icons.ChevronUp, Size = ChevronSize };
        private readonly Icon _downChevron = new() { Source = Icons.ChevronDown, Size = ChevronSize };
        private DispatcherTimer? _repeat;
        private int _held;
        private long _pointerId;

        public Stepper(NumberBox box)
        {
            _box = box;
            _up = new Half(box, 1) { _upChevron };
            _down = new Half(box, -1) { _downChevron };
            AddChild(_up);
            AddChild(_down);
            Cursor = PointerCursor.Arrow;
            FocusOnPress = false;
        }

        /// <summary>
        /// Measured at the height it is arranged at, the chevrons' size: <see cref="ChevronSize"/>, or in a stepper too short for
        /// two of them meeting in the middle (a box in a small font), as large as fits, so neither runs past it.
        /// </summary>
        // Always as wide as the stepper and asking for no height: a chevron measured again only arranges it again.
        private protected override bool SizeDependsOnChildren => false;

        protected override Size MeasureOverride(Size available)
        {
            var chevron = float.IsFinite(available.Height) ? Math.Clamp(MathF.Floor((available.Height / 2) + Overlap), 0, ChevronSize) : ChevronSize;
            _upChevron.Size = chevron;
            _downChevron.Size = chevron;
            _up.Measure(available);
            _down.Measure(available);
            return new Size(StepperWidth, 0);
        }

        protected override void ArrangeOverride(Rect content)
        {
            var half = content.Height / 2;
            var size = _up.DesiredSize;
            var x = content.X + MathF.Round((content.Width - size.Width) / 2);
            // Each in its half, reaching a point past the middle; kept within the stepper where rounding would put it out.
            var up = Math.Clamp(MathF.Round(half - size.Height + Overlap), 0, MathF.Max(0, content.Height - size.Height));
            var down = Math.Clamp(MathF.Round(half - Overlap), 0, MathF.Max(0, content.Height - size.Height));
            _up.Arrange(new Rect(x, content.Y + up, size.Width, size.Height));
            _down.Arrange(new Rect(x, content.Y + down, size.Width, size.Height));
        }

        protected override void OnRender(DrawingContext context)
        {
            var theme = Theme;
            var half = Bounds.Height / 2;
            if (_held != 0)
            {
                var pressed = _held > 0 ? new Rect(0, 0, Bounds.Width, half) : new Rect(0, half, Bounds.Width, Bounds.Height - half);
                context.FillRectangle(pressed, theme.ControlFillPressed, new CornerRadius(3));
            }
        }

        protected internal override bool HitTestCore(Point point) => true;

        protected internal override bool UsesPresses => true;

        protected internal override void OnPointerDown(PointerEventArgs e)
        {
            base.OnPointerDown(e);
            if (e.Handled || e.ChangedButton != PointerButtons.Primary || _held != 0) return;
            e.Handled = true;
            var direction = e.GetPosition(this).Y < Bounds.Height / 2 ? 1 : -1;
            if (!_box.CanStep(direction)) return;
            e.Capture(this);
            _pointerId = e.PointerId;
            _held = direction;
            // The keyboard comes to the box, as a press on its text would bring it.
            if (!_box.IsFocused && _box.Focusable) _ = _box.Focus();
            _box.StepBy(direction);
            InvalidateVisual();
            if (Window is { } window)
            {
                _repeat ??= window.Dispatcher.CreateTimer(Repeat);
                _repeat.Start(s_repeatDelay);
            }
        }

        private void Repeat()
        {
            if (_held == 0 || !_box.CanStep(_held))
            {
                Release();
                return;
            }
            _box.StepBy(_held);
            _repeat?.Start(s_repeatInterval);
        }

        protected internal override void OnPointerUp(PointerEventArgs e)
        {
            base.OnPointerUp(e);
            if (_held == 0 || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
            e.Handled = true;
            Release();
        }

        protected internal override void OnPointerCancel(PointerEventArgs e)
        {
            base.OnPointerCancel(e);
            if (e.PointerId == _pointerId) Release();
        }

        protected override void OnDetached()
        {
            Release();
            _repeat?.Dispose();
            _repeat = null;
            base.OnDetached();
        }

        /// <summary>The value or its bounds changed: whether each half can step may have.</summary>
        public void OnStepsChanged() => InvalidateVisualTree();

        private void Release()
        {
            _repeat?.Stop();
            if (_held == 0) return;
            _held = 0;
            InvalidateVisual();
        }

        /// <summary>A chevron: in the secondary color while it can step that way, the disabled one at the bound.</summary>
        private sealed class Half(NumberBox box, int direction) : Box
        {
            protected internal override Brush? ContentForeground =>
                base.ContentForeground ?? (box.CanStep(direction) ? Theme.SecondaryForeground : Theme.DisabledForeground);
        }
    }
}
