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
    private ButtonStyle _style;

    public Button()
    {
    }

    /// <summary>A button showing <paramref name="text"/>, in its middle when the button is made wider or taller than it.</summary>
    public Button(string text)
    {
        Content = TextContent(text);
    }

    public Button(Element content)
    {
        Content = content;
    }

    /// <summary>
    /// The label of a button made with text: in the button's middle, as a button's words are, when the button is given
    /// more room than they take. Content an app gives is placed as it says.
    /// </summary>
    internal static Label TextContent(string text = "") =>
        new(text) { HorizontalAlignment = Alignment.Center, VerticalAlignment = Alignment.Center };

    /// <summary>How the button draws itself around its content.</summary>
    public ButtonStyle Style
    {
        get => _style;
        set
        {
            if (_style == value) return;
            var padding = value == ButtonStyle.Plain || _style == ButtonStyle.Plain;
            _style = value;
            // The content's foreground follows the accent; a plain button has no padding of its own.
            InvalidateVisualTree();
            if (padding) InvalidateMeasure();
        }
    }

    protected override Thickness DefaultPadding => _style == ButtonStyle.Plain ? default : Theme.ControlPadding;

    /// <summary>The theme's control corner radius, but for a plain button, whose look is the app's (square unless given one).</summary>
    protected override CornerRadius DefaultCornerRadius => _style == ButtonStyle.Plain ? default : new(Theme.ControlCornerRadius);

    /// <summary>The theme's <see cref="Theme.ControlShadow"/> under an enabled standard button, which sits raised on its surface.</summary>
    protected override BoxShadow? DefaultShadow => _style == ButtonStyle.Standard && IsEffectivelyEnabled ? Theme.ControlShadow : null;

    /// <summary>
    /// Whether the button shows as held in (a toggle button that is on): drawn as while pressed, its text and icons in
    /// the accent color unless it is filled with it.
    /// </summary>
    private protected virtual bool IsHeldIn => false;

    /// <summary>Whether the button is drawn as while pressed, its content as it is (a menu button whose menu is open).</summary>
    private protected virtual bool ShowsPressed => false;

    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (_style switch
        {
            ButtonStyle.Accent => Theme.AccentForeground,
            ButtonStyle.Destructive => Theme.ErrorForeground,
            _ => IsHeldIn && IsEffectivelyEnabled ? Theme.Accent : null,
        });

    protected override void OnRender(DrawingContext context)
    {
        var theme = Theme;
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        var radius = CornerRadius;
        var enabled = IsEffectivelyEnabled;
        var pressed = enabled && (IsPressed || IsHeldIn || ShowsPressed);
        var over = enabled && IsPointerOver;
        switch (_style)
        {
            case ButtonStyle.Standard or ButtonStyle.Accent or ButtonStyle.Destructive when !enabled:
                context.FillRectangle(bounds, theme.ControlFillDisabled, radius);
                context.DrawBorder(bounds, 1, theme.Border, radius);
                return;
            case ButtonStyle.Accent or ButtonStyle.Destructive:
                context.FillRectangle(bounds, _style == ButtonStyle.Accent ? theme.Accent : theme.Error, radius);
                // Lighter under the pointer, darker pressed.
                if (pressed) context.FillRectangle(bounds, new Color(0, 0, 0, 0.18f), radius);
                else if (over) context.FillRectangle(bounds, new Color(1, 1, 1, 0.14f), radius);
                break;
            case ButtonStyle.Borderless:
                // Nothing at rest: a fill shows it can be pressed once the pointer is on it.
                if (pressed || over) context.FillRectangle(bounds, pressed ? theme.ControlFillPressed : theme.ControlFillHover, radius);
                break;
            case ButtonStyle.Plain:
                // The content and the element's background are its look; pressing darkens them a little.
                if (pressed) context.FillRectangle(bounds, new Color(0, 0, 0, 0.08f), radius);
                break;
            default:
                context.FillRectangle(bounds, pressed ? theme.ControlFillPressed : over ? theme.ControlFillHover : theme.ControlFill, radius);
                context.DrawBorder(bounds, 1, theme.ControlBorder, radius);
                break;
        }
        if (IsFocusVisible)
        {
            // Just outside the button.
            var width = theme.FocusRingWidth;
            context.DrawBorder(bounds.Inflate(width), width, theme.FocusRing, new CornerRadius(radius.TopLeft + width));
        }
    }
}

/// <summary>How a <see cref="Button"/> draws itself around its content.</summary>
public enum ButtonStyle
{
    /// <summary>Filled and bordered in the theme's control colors: most actions.</summary>
    Standard,

    /// <summary>Filled with the theme's accent: the default action of a form, or the chosen one of several.</summary>
    Accent,

    /// <summary>No fill or border until the pointer is over it or presses it: toolbar actions and links.</summary>
    Borderless,

    /// <summary>
    /// Nothing but its focus ring, a slight darkening while pressed, and no padding of its own: what it looks like is
    /// its content and the element's background (list rows, tiles, a selection that draws itself).
    /// </summary>
    Plain,

    /// <summary>
    /// Filled with the theme's <see cref="Theme.Error"/> color: an action that destroys something (Delete, Erase), as a
    /// dialog's button that confirms it.
    /// </summary>
    Destructive,
}
