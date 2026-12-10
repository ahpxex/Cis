using System.Numerics;
using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A box the user ticks or clears, with what it is about beside it: pressing it (anywhere, its content included) with
/// the pointer, Space or Enter switches <see cref="IsChecked"/>. Assistive technology reads it as a check box, ticked
/// or not, labeled by its content.
/// </summary>
/// <remarks>
/// The box is drawn at the start of the control, centered across its height; the content follows it after a gap. A
/// check box without content is the box alone (give it an <see cref="Element.AccessibilityLabel"/>).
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
            _style = value;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    private float MarkSize => _style == CheckBoxStyle.Round ? RoundSize : BoxSize;

    /// <summary>Switches <see cref="IsChecked"/>, then raises <see cref="ButtonBase.Click"/>.</summary>
    protected override void OnClick()
    {
        IsChecked = !_isChecked;
        base.OnClick();
    }

    // The box takes the start of the content area.
    protected override Thickness DefaultPadding => new(Content is null ? MarkSize : MarkSize + Gap, 0, 0, 0);

    protected override Size MeasureOverride(Size available)
    {
        var content = base.MeasureOverride(available);
        return new Size(content.Width, MathF.Max(content.Height, MarkSize));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.CheckBox;

    protected internal override AccessibilityStates DefaultAccessibilityStates => _isChecked ? AccessibilityStates.Checked : AccessibilityStates.None;

    protected override void OnRender(DrawingContext context)
    {
        if (_style == CheckBoxStyle.Round)
        {
            RenderRound(context);
            return;
        }
        var theme = Theme;
        var box = new Rect(0, MathF.Round((Bounds.Height - BoxSize) / 2), BoxSize, BoxSize);
        var radius = new CornerRadius(4);
        var enabled = IsEffectivelyEnabled;
        if (_isChecked)
        {
            context.FillRectangle(box, enabled ? theme.Accent : theme.ControlFillDisabled, radius);
            if (!enabled) context.DrawBorder(box, 1, theme.Border, radius);
            else if (IsPressed) context.FillRectangle(box, new Color(0, 0, 0, 0.18f), radius);
            else if (IsPointerOver) context.FillRectangle(box, new Color(1, 1, 1, 0.14f), radius);
            using (context.PushTransform(Matrix3x2.CreateTranslation(box.X, box.Y)))
            {
                context.StrokePath(s_mark, new StrokeStyle(2, LineCap.Round, LineJoin.Round), enabled ? theme.AccentForeground : theme.DisabledForeground);
            }
        }
        else
        {
            var fill = !enabled ? theme.ControlFillDisabled : IsPressed ? theme.ControlFillPressed : IsPointerOver ? theme.ControlFillHover : theme.ControlFill;
            context.FillRectangle(box, fill, radius);
            context.DrawBorder(box, 1, theme.Border, radius);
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
            : theme.Border;
        context.DrawCircleOutline(center, Radius - 0.75f, 1.5f, ring);
        if (_isChecked) context.FillCircle(center, Radius - 4, enabled ? theme.Accent : theme.DisabledForeground);
        else if (pressed) context.FillCircle(center, Radius - 4, theme.ControlFillPressed);
        if (IsFocusVisible)
        {
            var width = theme.FocusRingWidth;
            context.DrawCircleOutline(center, Radius + width / 2, width, theme.FocusRing);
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
}
