using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// A control the user presses to act: with the pointer (released over it), or with the keyboard while it has focus
/// (Space, released; Enter, at once). It shows when the pointer is over it, while it is pressed, when it is disabled,
/// and a focus ring when it has focus from the keyboard.
/// </summary>
/// <remarks>
/// Its content is any element, usually a <see cref="Label"/>; text and icons in it draw in the foreground the button
/// suggests (the theme's, or its accent foreground). Its padding and corners come from the theme.
/// </remarks>
public class Button : ButtonBase
{
    private bool _isAccent;

    public Button()
    {
    }

    /// <summary>A button showing <paramref name="text"/>.</summary>
    public Button(string text)
    {
        Content = new Label(text);
    }

    public Button(Element content)
    {
        Content = content;
    }

    /// <summary>Whether the button stands out in the theme's accent: the default action of a form or a dialog.</summary>
    public bool IsAccent
    {
        get => _isAccent;
        set
        {
            if (_isAccent == value) return;
            _isAccent = value;
            InvalidateVisualTree();
        }
    }

    protected override Thickness DefaultPadding => Theme.ControlPadding;

    protected internal override Brush? ContentForeground => base.ContentForeground ?? (_isAccent ? Theme.AccentForeground : null);

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = new CornerRadius(theme.ControlCornerRadius);
        if (!IsEffectivelyEnabled)
        {
            context.FillRectangle(bounds, theme.ControlFillDisabled, radius);
            context.DrawBorder(bounds, 1, theme.Border, radius);
            return;
        }
        var pressed = IsPressed;
        var over = IsPointerOver;
        if (_isAccent)
        {
            context.FillRectangle(bounds, theme.Accent, radius);
            // Lighter under the pointer, darker pressed.
            if (pressed) context.FillRectangle(bounds, new Color(0, 0, 0, 0.18f), radius);
            else if (over) context.FillRectangle(bounds, new Color(1, 1, 1, 0.14f), radius);
        }
        else
        {
            context.FillRectangle(bounds, pressed ? theme.ControlFillPressed : over ? theme.ControlFillHover : theme.ControlFill, radius);
            context.DrawBorder(bounds, 1, theme.Border, radius);
        }
        if (IsFocusVisible)
        {
            // Just outside the button.
            var width = theme.FocusRingWidth;
            context.DrawBorder(bounds.Inflate(width), width, theme.FocusRing, new CornerRadius(radius.TopLeft + width));
        }
    }
}
