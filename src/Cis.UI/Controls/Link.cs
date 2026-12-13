using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>
/// Words that take the user somewhere: drawn in the accent color, as the Mac draws a link in an app, with the pointing
/// hand for a pointer. Pressed with the pointer, or Space or Enter with focus, it raises
/// <see cref="ButtonBase.Click"/> and then opens <see cref="Url"/>, when it has one, in the app the system has for it (a
/// browser for a web address). It reads as a link, named by its words.
/// </summary>
/// <remarks>
/// A link that goes somewhere in the app (another page, a book's chapter) handles <see cref="ButtonBase.Click"/> and has
/// no URL. It takes no room around its words beyond the focus ring, which is drawn outside them, so it sits in a line
/// of text as the text does; one there is <see cref="IsUnderlined"/>, so it isn't told from the words around it by its
/// color alone.
/// </remarks>
public class Link : ButtonBase
{
    private readonly Label _text = new() { VerticalAlignment = Alignment.Center };
    private Uri? _url;

    public Link()
    {
        Content = _text;
    }

    public Link(string text)
        : this()
    {
        _text.Text = text;
    }

    /// <summary>The link's words.</summary>
    public string Text
    {
        get => _text.Text;
        set => _text.Text = value;
    }

    /// <summary>Whether the words are underlined: a link in a line of text, among words in another color only by a little.</summary>
    public bool IsUnderlined
    {
        get => _text.Decoration == TextDecoration.Underline;
        set => _text.Decoration = value ? TextDecoration.Underline : TextDecoration.None;
    }

    /// <summary>Where a press takes the user, opened in the app the system has for it; null for a link the app handles itself.</summary>
    /// <exception cref="ArgumentException">The URL is relative.</exception>
    public Uri? Url
    {
        get => _url;
        set
        {
            if (value is { IsAbsoluteUri: false }) throw new ArgumentException($"'{value}' is not an absolute URL.", nameof(value));
            _url = value;
        }
    }

    /// <summary>
    /// Raises <see cref="ButtonBase.Click"/>, then opens <see cref="Url"/> with the platform the link's window is open on,
    /// even if the handler took the link away or closed the window.
    /// </summary>
    protected override void OnClick()
    {
        var platform = Window?.Platform;
        var url = _url;
        base.OnClick();
        if (url is not null) platform?.OpenUrl(url);
    }

    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (IsEffectivelyEnabled ? Theme.Accent : null);

    protected internal override PointerCursor? CursorAt(Point point) =>
        base.CursorAt(point) ?? (IsEffectivelyEnabled ? PointerCursor.PointingHand : null);

    protected override void OnRender(DrawingContext context)
    {
        if (!IsFocusVisible) return;
        var theme = Theme;
        var width = theme.FocusRingWidth;
        var radius = theme.ControlCornerRadius / 2;
        context.DrawBorder(new Rect(0, 0, Bounds.Width, Bounds.Height).Inflate(width + 2), width, theme.FocusRing, new CornerRadius(radius + width + 2));
    }

    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Link;
}
