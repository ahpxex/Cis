using Cis.Graphics;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>Whether text breaks into lines to fit the width it is given.</summary>
public enum TextWrapping
{
    /// <summary>Lines break where the text allows to fit the width (and at line separators).</summary>
    Wrap,

    /// <summary>Lines break only at line separators; text wider than the element runs past it.</summary>
    NoWrap,
}

/// <summary>
/// Text, laid out and drawn by the framework (<see cref="TextLayout"/>): shaped, broken into lines, ordered for
/// bidirectional text, set in the theme's font unless given its own.
/// </summary>
/// <remarks>
/// Text needs the window's fonts, so a label outside an open window measures as empty and draws nothing.
/// </remarks>
public class Label : Element
{
    private string _text;
    private FontDescription? _font;
    private float _fontSize = float.NaN;
    private float _fontWeight = float.NaN;
    private string _language = "";
    private Brush? _foreground;
    private TextAlignment _textAlignment;
    private TextWrapping _wrapping;

    private TextLayout? _layout;
    private bool _textChanged = true;
    // The style the layout was set in, and what it was made from, so that it is made again only when they change.
    private TextStyle? _style;
    private FontDescription? _styleFont;
    private float _styleWeight;
    private float _naturalWidth;

    public Label()
        : this("")
    {
    }

    public Label(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _text = text;
    }

    public string Text
    {
        get => _text;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_text == value) return;
            _text = value;
            _textChanged = true;
            InvalidateText();
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>A label reads as text: its own.</summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => Platform.AccessibilityRole.Text;

    protected internal override string? DefaultAccessibilityLabel => _text;

    /// <summary>The families and style of the text; null (the default) for the theme's.</summary>
    public FontDescription? Font
    {
        get => _font;
        set
        {
            if (Equals(_font, value)) return;
            _font = value;
            InvalidateText();
        }
    }

    /// <summary>The size of the text in logical units; NaN (the default) for the theme's.</summary>
    public float FontSize
    {
        get => _fontSize;
        set
        {
            if (!float.IsNaN(value) && !(value > 0 && float.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A font size is positive and finite, or NaN for the theme's.");
            }
            if (_fontSize.Equals(value)) return;
            _fontSize = value;
            InvalidateText();
        }
    }

    /// <summary>The weight of the text, from 1 to 1000 (400 regular, 700 bold); NaN (the default) for the font's.</summary>
    public float FontWeight
    {
        get => _fontWeight;
        set
        {
            if (!float.IsNaN(value) && !(value is >= 1 and <= 1000))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "A weight runs from 1 to 1000, or is NaN for the font's.");
            }
            if (_fontWeight.Equals(value)) return;
            _fontWeight = value;
            InvalidateText();
        }
    }

    /// <summary>The text's language as a BCP 47 tag, or empty: it picks fallback fonts for Han text and language forms.</summary>
    public string Language
    {
        get => _language;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_language == value) return;
            _language = value;
            InvalidateText();
        }
    }

    /// <summary>
    /// The text's brush; null (the default) for the foreground the label inherits (<see cref="Element.InheritedForeground"/>),
    /// or the theme's disabled foreground while disabled.
    /// </summary>
    public Brush? Foreground
    {
        get => _foreground;
        set
        {
            if (_foreground == value) return;
            _foreground = value;
            InvalidateVisual();
        }
    }

    /// <summary>Where lines sit between the edges of the label's content.</summary>
    public TextAlignment TextAlignment
    {
        get => _textAlignment;
        set
        {
            if (_textAlignment == value) return;
            _textAlignment = value;
            InvalidateVisual();
        }
    }

    public TextWrapping Wrapping
    {
        get => _wrapping;
        set
        {
            if (_wrapping == value) return;
            _wrapping = value;
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// The laid-out text, once the label has been measured in an open window: its lines, runs and glyphs, for hit
    /// testing characters, carets and selection. Don't change it; set the label's properties.
    /// </summary>
    public TextLayout? Layout => _layout;

    protected override Size MeasureOverride(Size available)
    {
        if (Prepare() is not { } layout) return Size.Zero;
        var wrap = _wrapping == TextWrapping.Wrap && float.IsFinite(available.Width);
        layout.MaxWidth = wrap ? available.Width : float.PositiveInfinity;
        if (!wrap) _naturalWidth = layout.Width;
        return new Size(layout.Width, layout.Height);
    }

    protected override void OnRender(DrawingContext context)
    {
        if (Prepare() is not { } layout) return;
        var content = ContentBounds;
        // Lines sit between the content's edges: wrapped text breaks at its width (lines that fit what was measured
        // fit it), and unwrapped text that fits is aligned in it; unwrapped text that doesn't runs past it.
        var fits = _wrapping == TextWrapping.Wrap || content.Width >= _naturalWidth;
        layout.MaxWidth = fits ? content.Width : float.PositiveInfinity;
        layout.Alignment = _textAlignment;
        var brush = _foreground ?? (IsEffectivelyEnabled ? InheritedForeground : Theme.DisabledForeground);
        layout.Draw(context, content.Position, brush);
    }

    private void InvalidateText()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>The layout, with the label's text in its current style; null outside an open window.</summary>
    private TextLayout? Prepare()
    {
        if (Window is not { IsOpen: true } window) return null;
        if (_layout is null || _layout.Fonts != window.Fonts)
        {
            _layout = new TextLayout(window.Fonts);
            _textChanged = true;
        }
        var style = Style();
        if (_textChanged || !ReferenceEquals(style, _style))
        {
            _layout.SetText(_text, style);
            _style = style;
            _textChanged = false;
        }
        return _layout;
    }

    private TextStyle Style()
    {
        var theme = Theme;
        var font = _font ?? theme.Font;
        var weight = float.IsNaN(_fontWeight) ? font.Weight : _fontWeight;
        var size = float.IsNaN(_fontSize) ? theme.FontSize : _fontSize;
        if (_style is { } style && ReferenceEquals(_styleFont, font) && _styleWeight == weight && style.Size == size && style.Language == _language)
        {
            return style;
        }
        var weighted = weight == font.Weight
            ? font
            : new FontDescription(font.Families, weight, font.Width, font.Style, font.ObliqueAngle, font.OpticalSizing, font.Variations);
        _styleFont = font;
        _styleWeight = weight;
        return new TextStyle(weighted, size, _language);
    }
}
