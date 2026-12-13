using Cis.Graphics;
using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// A panel shown beside the control that opened it, over the window's content, as reading settings hang from a toolbar
/// button: a column of what it holds on the theme's surface, edged in its border color, rounded more than a card and
/// casting a soft shadow. The <c>Popover</c> function shows one in a <see cref="Popup"/> while a signal says it is open.
/// </summary>
/// <remarks>
/// It reads as a group, named by its <see cref="Element.AccessibilityLabel"/>. Its text is in the theme's foreground
/// whatever color the control it hangs from gives its own. A background, border color or width, corner radius, padding,
/// shadow or text color of its own takes the place of each.
/// </remarks>
public class Popover : StackPanel
{
    /// <summary>The space between a popover and the control it hangs from.</summary>
    public const float Gap = 6;

    /// <summary>The shadow a popover casts unless given one of its own.</summary>
    public static readonly BoxShadow DefaultShadow = new(new Color(0, 0, 0, 0.22f), 0, 8, 24);

    public Popover()
    {
        Spacing = 12;
        Shadow = DefaultShadow;
    }

    protected override Thickness DefaultPadding => new(16);

    protected override CornerRadius DefaultCornerRadius => new(Theme.CardCornerRadius + 2);

    private protected override float DefaultBorderWidth => 1;

    /// <summary>
    /// The theme's text color, not that of the button it hangs from: a popup takes its anchor's, and a toolbar button's
    /// may be dimmed, or an accent button's white.
    /// </summary>
    protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.Foreground;

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Group;

    /// <summary>A press anywhere in it is in it, between its children too: it doesn't fall through to what is behind.</summary>
    protected internal override bool HitTestCore(Point point) => true;

    protected override void OnRender(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (Background is null) context.FillRectangle(bounds, Theme.Surface, CornerRadius);
        if (BorderBrush is null || BorderWidth == 0)
        {
            context.DrawBorder(bounds, BorderWidth > 0 ? BorderWidth : DefaultBorderWidth, BorderBrush ?? Theme.Border, CornerRadius);
        }
        base.OnRender(context);
    }
}
