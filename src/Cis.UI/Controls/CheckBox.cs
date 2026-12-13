using System.Numerics;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A box the user ticks or clears, with what it is about beside it: pressing it (anywhere, its content included) with
/// the pointer, Space or Enter switches <see cref="IsChecked"/>. Assistive technology reads it as a check box, ticked
/// or not, labeled by its content; drawn as a switch (<see cref="CheckBoxStyle.Switch"/>), as a switch, on or off.
/// </summary>
/// <remarks>
/// <para>
/// The box is drawn at the start of the control, centered across its height; the content follows it after a gap. A
/// check box without content is the box alone (give it an <see cref="Element.AccessibilityLabel"/>).
/// </para>
/// <para>
/// A switch is drawn the other way round, as the rows of a settings page are: the content at the start and the switch
/// at the end of the control, so one stretched across a row puts its words on the left and the switch on the right.
/// Its knob slides between the ends when it is switched (<see cref="SwitchTime"/>).
/// </para>
/// </remarks>
public class CheckBox : ButtonBase
{
    /// <summary>The side of the box, in logical units.</summary>
    public const float BoxSize = 16;

    /// <summary>The space between the box and the content.</summary>
    public const float Gap = 8;

    // The tick, in the box's coordinates.
    private static readonly Graphics.Path s_mark = new PathBuilder().MoveTo(new Point(4, 8.5f)).LineTo(new Point(7, 11.5f)).LineTo(new Point(12, 5)).Build();

    private bool _isChecked;
    private CheckBoxStyle _style;

    /// <summary>The diameter of a round box.</summary>
    public const float RoundSize = 20;

    /// <summary>The width of a switch's track.</summary>
    public const float SwitchWidth = 36;

    /// <summary>The height of a switch's track, and the diameter of its ends.</summary>
    public const float SwitchHeight = 20;

    /// <summary>How long a switch's knob takes to slide from one end to the other.</summary>
    public static readonly TimeSpan SwitchTime = TimeSpan.FromMilliseconds(150);

    // Where a switch's knob is, from 0 (off) to 1 (on): moving while the window shows it, else at its end.
    private Animation<float>? _knob;

    public CheckBox()
    {
    }

    /// <summary>A check box labeled <paramref name="text"/>.</summary>
    public CheckBox(string text)
    {
        Content = new Label(text);
    }

    /// <summary>Whether the box is ticked.</summary>
    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            _knob?.Target = value ? 1 : 0;
            InvalidateVisual();
            NotifyAccessibilityChanged(AccessibilityChanges.States);
            CheckedChanged?.Invoke(value);
        }
    }

    /// <summary>Raised with the new state whenever <see cref="IsChecked"/> changes, by the user or by the app.</summary>
    public event Action<bool>? CheckedChanged;

    /// <summary>How the box is drawn.</summary>
    public CheckBoxStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            var wasSwitch = _style == CheckBoxStyle.Switch;
            _style = value;
            InvalidateMeasure();
            InvalidateVisual();
            if (wasSwitch == (value == CheckBoxStyle.Switch)) return;
            UpdateKnob();
            // It reads as another kind of node: the one standing for it ends.
            Window?.OnAccessibilityExposureChanged(this);
        }
    }

    private float MarkSize => _style switch
    {
        CheckBoxStyle.Round => RoundSize,
        CheckBoxStyle.Switch => SwitchHeight,
        _ => BoxSize,
    };

    protected override void OnAttached()
    {
        base.OnAttached();
        UpdateKnob();
    }

    protected override void OnDetached()
    {
        DropKnob();
        base.OnDetached();
    }

    /// <summary>A switch in a window has a knob that slides; anything else has none.</summary>
    private void UpdateKnob()
    {
        if (_style != CheckBoxStyle.Switch || Window is not { } window)
        {
            DropKnob();
            return;
        }
        _knob ??= new Animation<float>(window, _isChecked ? 1 : 0, SwitchTime, Easing.EaseInOut, static (from, to, t) => Interpolate.Number(from, to, t), "a switch's knob");
    }

    private void DropKnob()
    {
        _knob?.Dispose();
        _knob = null;
    }

    /// <summary>Switches <see cref="IsChecked"/>, then raises <see cref="ButtonBase.Click"/>.</summary>
    protected override void OnClick()
    {
        IsChecked = !_isChecked;
        base.OnClick();
    }

    // The box takes the start of the content area; a switch, the end.
    protected override Thickness DefaultPadding => _style == CheckBoxStyle.Switch
        ? new(0, 0, Content is null ? SwitchWidth : SwitchWidth + Gap, 0)
        : new(Content is null ? MarkSize : MarkSize + Gap, 0, 0, 0);

    protected override Size MeasureOverride(Size available)
    {
        var content = base.MeasureOverride(available);
        return new Size(content.Width, MathF.Max(content.Height, MarkSize));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole =>
        _style == CheckBoxStyle.Switch ? Platform.AccessibilityRole.Switch : Platform.AccessibilityRole.CheckBox;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChecked ? AccessibilityStates.Checked : AccessibilityStates.None;

    protected override void OnRender(DrawingContext context)
    {
        if (_style == CheckBoxStyle.Round)
        {
            RenderRound(context);
            return;
        }
        if (_style == CheckBoxStyle.Switch)
        {
            RenderSwitch(context);
            return;
        }
        var theme = Theme;
        var box = new Rect(0, MathF.Round((Bounds.Height - BoxSize) / 2), BoxSize, BoxSize);
        var radius = new CornerRadius(4);
        var enabled = IsEffectivelyEnabled;
        if (_isChecked)
        {
            // Faded while disabled, the mark with it.
            context.FillRectangle(box, enabled ? theme.Accent : theme.Disabled(theme.Accent), radius);
            if (enabled && IsPressed) context.FillRectangle(box, new Color(0, 0, 0, 0.16f), radius);
            else if (enabled && IsPointerOver) context.FillRectangle(box, new Color(1, 1, 1, 0.12f), radius);
            using (context.PushTransform(Matrix3x2.CreateTranslation(box.X, box.Y)))
            {
                context.StrokePath(s_mark, new StrokeStyle(2, LineCap.Round, LineJoin.Round), enabled ? theme.AccentForeground : theme.Disabled(theme.AccentForeground));
            }
        }
        else
        {
            context.FillRectangle(box, enabled ? theme.ControlFill : theme.ControlFillDisabled, radius);
            if (enabled && (IsPressed || IsPointerOver)) context.FillRectangle(box, IsPressed ? theme.ControlFillPressed : theme.ControlFillHover, radius);
            context.DrawBorder(box, 1, enabled ? theme.ControlBorder : theme.Border, radius);
        }
        if (IsFocusVisible)
        {
            // Just outside the box.
            var width = theme.FocusRingWidth;
            context.DrawBorder(box.Inflate(width), width, theme.FocusRing, new CornerRadius(radius.TopLeft + width));
        }
    }

    /// <summary>
    /// A ring, filled with a dot in the accent once ticked: what a list of things to do ticks off. The ring darkens
    /// under the pointer and the dot shows faintly while pressed.
    /// </summary>
    private void RenderRound(DrawingContext context)
    {
        var theme = Theme;
        const float Radius = RoundSize / 2;
        var center = new Point(Radius, MathF.Round(Bounds.Height / 2));
        var enabled = IsEffectivelyEnabled;
        var pressed = enabled && IsPressed;
        Brush ring = !enabled ? theme.DisabledForeground
            : _isChecked ? theme.Accent
            : IsPointerOver || pressed ? theme.SecondaryForeground
            : theme.ControlBorder;
        context.DrawCircleOutline(center, Radius - 0.75f, 1.5f, ring);
        if (_isChecked) context.FillCircle(center, Radius - 4, enabled ? theme.Accent : theme.DisabledForeground);
        else if (pressed) context.FillCircle(center, Radius - 4, theme.ControlFillPressed);
        if (IsFocusVisible)
        {
            var width = theme.FocusRingWidth;
            context.DrawCircleOutline(center, Radius + width / 2, width, theme.FocusRing);
        }
    }

    /// <summary>
    /// A track with round ends at the end of the control, filled with the accent when on (with the control border's
    /// gray when off, darker under the pointer), and a white knob with a soft shadow that slides from end to end.
    /// </summary>
    private void RenderSwitch(DrawingContext context)
    {
        var theme = Theme;
        var track = new Rect(MathF.Max(0, Bounds.Width - SwitchWidth), MathF.Round((Bounds.Height - SwitchHeight) / 2), SwitchWidth, SwitchHeight);
        var radius = new CornerRadius(SwitchHeight / 2);
        var enabled = IsEffectivelyEnabled;
        // Read in drawing, so the switch draws again as the knob moves.
        var at = _knob?.Value.Value ?? (_isChecked ? 1 : 0);
        var off = !enabled ? theme.Border
            : IsPressed ? Color.Lerp(theme.ControlBorder, theme.Foreground, 0.24f)
            : IsPointerOver ? Color.Lerp(theme.ControlBorder, theme.Foreground, 0.12f)
            : theme.ControlBorder;
        context.FillRectangle(track, off, radius);
        if (at > 0)
        {
            // The accent fills in as the knob goes over, so a switch half way is half lit.
            var on = enabled ? theme.Accent : theme.Disabled(theme.Accent);
            using (context.PushOpacity(at)) context.FillRectangle(track, on, radius);
        }
        const float Inset = 2;
        var diameter = SwitchHeight - (2 * Inset);
        var knob = new Point(track.X + Inset + (diameter / 2) + (at * (SwitchWidth - SwitchHeight)), track.Y + (SwitchHeight / 2));
        context.FillCircle(new Point(knob.X, knob.Y + 0.5f), (diameter / 2) + 0.5f, new Color(0, 0, 0, 0.18f));
        // Opaque even while disabled, as it covers the track.
        context.FillCircle(knob, diameter / 2, enabled ? new Color(1, 1, 1) : theme.ControlFill);
        if (enabled && IsPressed) context.FillCircle(knob, diameter / 2, new Color(0, 0, 0, 0.08f));
        if (IsFocusVisible)
        {
            var width = theme.FocusRingWidth;
            context.DrawBorder(track.Inflate(width), width, theme.FocusRing, new CornerRadius(radius.TopLeft + width));
        }
    }

    internal override void AddDetails(ElementDetails details) => details.Add("Checked", ElementDetails.Bool(IsChecked));
}

/// <summary>How a <see cref="CheckBox"/> is drawn.</summary>
public enum CheckBoxStyle
{
    /// <summary>A rounded square, filled with the accent and ticked once checked: options and settings.</summary>
    Standard,

    /// <summary>A ring, with a dot in the accent once checked: items in a list of things to do.</summary>
    Round,

    /// <summary>
    /// A switch at the end of the control, after its content, lit with the accent when on: a setting that takes effect
    /// at once. Assistive technology reads it as a switch.
    /// </summary>
    Switch,
}
