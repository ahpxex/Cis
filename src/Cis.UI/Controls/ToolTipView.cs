using Cis.Graphics;

namespace Cis.UI;

/// <summary>
/// The bubble a window shows an element's tooltip in (see <see cref="Element.ToolTip"/>): small text on the theme's
/// surface, wrapped to a few hundred points, in a popup input passes through. One per window, shown again for each.
/// </summary>
internal sealed class ToolTipView : Element
{
    /// <summary>How long the pointer rests on an element before its tooltip shows.</summary>
    internal static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(600);

    /// <summary>How soon after a tooltip went, the pointer moving off its element, another shows at once.</summary>
    internal static readonly TimeSpan ReshowPeriod = TimeSpan.FromMilliseconds(500);

    /// <summary>How tall the pointer is taken to be: a tooltip goes below this much under where it points, clear of its arrow.</summary>
    internal const float PointerHeight = 20;

    /// <summary>The widest its text gets before it wraps.</summary>
    internal const float MaxTextWidth = 300;

    private readonly ToolTipText _text = new() { MaxWidth = MaxTextWidth };

    public ToolTipView()
    {
        // The element it is about reads the text as its help.
        IsAccessibilityHidden = true;
        AddChild(_text);
    }

    /// <summary>The text shown.</summary>
    public string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    protected override Thickness DefaultPadding => new(8, 4);

    /// <summary>The theme's <see cref="Theme.PopupShadow"/>, a third as far: a tip sits close over what it is about.</summary>
    protected override BoxShadow? DefaultShadow
    {
        get
        {
            var shadow = Theme.PopupShadow;
            return shadow with { OffsetY = shadow.OffsetY / 3, Blur = shadow.Blur / 3 };
        }
    }

    protected override CornerRadius DefaultCornerRadius => new(Theme.ControlCornerRadius);

    private protected override float DefaultBorderWidth => 1;

    /// <summary>The theme's text color, not that of the element it is about: a popup takes its anchor's, and an accent button's is white.</summary>
    protected internal override Brush? ContentForeground => base.ContentForeground ?? Theme.Foreground;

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

    private sealed class ToolTipText : Label
    {
        private protected override float DefaultFontSize(Theme theme) => theme.FontSize - 2;
    }
}
