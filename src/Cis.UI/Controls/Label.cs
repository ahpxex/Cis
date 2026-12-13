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

/// <summary>Which of the theme's text colors a <see cref="Label"/> draws in when it isn't given a foreground.</summary>
public enum LabelStyle
{
    /// <summary>The foreground it inherits: the theme's, or what the control it is in suggests (an accent button's).</summary>
    Standard,

    /// <summary>
    /// The theme's <see cref="Theme.SecondaryForeground"/>: what is said about something else, smaller in importance
    /// (a setting's description, a date under a title). Like inherited text, and unlike a foreground of its own, it
    /// gives way to the theme's disabled foreground while the label is disabled.
    /// </summary>
    Secondary,
}

/// <summary>
/// Text, laid out and drawn by the framework (<see cref="TextLayout"/>): shaped, broken into lines, ordered for
/// bidirectional text, set in the theme's font unless given its own.
/// </summary>
/// <remarks>
/// <para>
/// Text needs the window's fonts, so a label outside an open window measures as empty and draws nothing.
/// </para>
/// <para>
/// Text that changes often (a page number) can be given as characters (<see cref="SetText(TextBuilder)"/>), kept in
/// a buffer of the label's own: showing a new value then makes no string, unless something asks for
/// <see cref="Text"/> (assistive technology reading the label, once it does). Given that way, parts of the text may
/// have weights of their own.
/// </para>
/// </remarks>
public class Label : Element
{
    // The text: always in the buffer, and as a string while there is one (given as one, or made when asked for).
    private readonly TextBuilder _content = new();
    // Whether the label had no text when its exposure was last settled: it is left out of the accessibility tree then.
    private bool _exposedEmpty;
    private string? _string;
    // What the layout holds when the text is cut short to keep to MaxLines: as much as fits, and an ellipsis.
    private readonly TextBuilder _cut = new();
    // Where the text may be cut to keep to MaxLines, reused from one fitting to the next.
    private readonly List<int> _cuts = new();
    private bool _showingCut;
    private TextStyleRun[] _styleRuns = new TextStyleRun[1];
    // The styles of the weights parts of the text have, made from the current style.
    private (float Weight, TextStyle Style)[] _weighted = [];
    private int _weightedCount;
    private FontDescription? _font;
    private float _fontSize = float.NaN;
    private float _fontWeight = float.NaN;
    private string _language = "";
    private TextAlignment _textAlignment;
    private TextWrapping _wrapping;
    private int _maxLines;
    private int _minLines;
    private LabelStyle _labelStyle;

    private TextLayout? _layout;
    // Lays out other texts in the label's style, to measure them (WidthOf).
    private TextLayout? _sizer;
    private bool _textChanged = true;
    private TextDecoration _decoration;
    // The width the layout's lines were last fitted to (NaN when they have to be fitted again).
    private float _fittedWidth = float.NaN;
    // Whether the lines were last fitted keeping words whole, as measuring for the least size does.
    private bool _fittedWholeWords;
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
        _content.Append(text);
        _string = text;
        _exposedEmpty = text.Length == 0;
    }

    /// <summary>
    /// Which of the theme's text colors the label draws in when it has no <see cref="Element.Foreground"/> of its own;
    /// <see cref="LabelStyle.Standard"/> by default.
    /// </summary>
    public LabelStyle Style
    {
        get => _labelStyle;
        set
        {
            if (_labelStyle == value) return;
            _labelStyle = value;
            InvalidateVisualTree();
        }
    }

    /// <summary>
    /// The brush the text is drawn in: the label's own foreground even while disabled; else, while disabled, the
    /// disabled foreground it inherits (the theme's, unless a control around it fades its content its own way); else the
    /// foreground it inherits (a secondary label's own suggestion first).
    /// </summary>
    internal Brush TextBrush => Foreground ?? (IsEffectivelyEnabled ? InheritedForeground : InheritedDisabledForeground);

    // A secondary label suggests the theme's secondary color for itself, ahead of what the controls around it suggest;
    // a foreground of its own comes first.
    protected internal override Brush? ContentForeground =>
        base.ContentForeground ?? (_labelStyle == LabelStyle.Secondary ? Theme.SecondaryForeground : null);

    /// <summary>
    /// The text. Given as characters (<see cref="SetText(TextBuilder)"/>), it is made into a string the first time it
    /// is asked for after each change.
    /// </summary>
    public string Text
    {
        get => _string ??= new string(_content.Span);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_string is not null ? _string == value : !_content.HasWeights && _content.Span.SequenceEqual(value)) return;
            _content.Clear();
            _content.Append(value);
            _string = value;
            TextChanged();
        }
    }

    /// <summary>
    /// Shows <paramref name="text"/>, copied into the label's own buffer, in the label's weight: nothing changes if it
    /// is the text shown, and showing another makes no string.
    /// </summary>
    public void SetText(ReadOnlySpan<char> text)
    {
        if (!_content.HasWeights && _content.Span.SequenceEqual(text)) return;
        _content.Clear();
        _content.Append(text);
        _string = null;
        TextChanged();
    }

    /// <summary>
    /// Shows what <paramref name="text"/> holds, copied into the label's own buffer, with the weights its parts were
    /// given: nothing changes if it is what is shown, and showing another makes no string. The builder may be reused.
    /// </summary>
    public void SetText(TextBuilder text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_content.ContentEquals(text)) return;
        _content.CopyFrom(text, text.Length);
        _string = null;
        TextChanged();
    }

    private void TextChanged()
    {
        _textChanged = true;
        InvalidateText();
        if (Window is { } window) window.ListingVersion++;
        // Becoming empty or no longer empty, the label leaves the accessibility tree or joins it.
        if ((_content.Length == 0) != _exposedEmpty)
        {
            _exposedEmpty = _content.Length == 0;
            Window?.OnAccessibilityExposureChanged(this);
        }
        else
        {
            NotifyAccessibilityChanged(AccessibilityChanges.Label);
        }
    }

    /// <summary>
    /// A label reads as text: its own. One with no text has nothing to read and is left out of the tree, as a blank
    /// line on a page is to a reader (an app that shows a message only sometimes can leave the label in place);
    /// <see cref="Element.AccessibilityRole"/> keeps it in.
    /// </summary>
    protected internal override AccessibilityRole? DefaultAccessibilityRole => _content.Length == 0 ? null : Platform.AccessibilityRole.Text;

    protected internal override string? DefaultAccessibilityLabel => Text;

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
    /// Lines drawn with the text, in its color, where its font puts them: an underline under a link's words while the
    /// pointer is over it. They change nothing of the label's size.
    /// </summary>
    public TextDecoration Decoration
    {
        get => _decoration;
        set
        {
            if (_decoration == value) return;
            _decoration = value;
            _textChanged = true;
            InvalidateVisual();
        }
    }

    /// <summary>
    /// The most lines the label shows; 0 (the default) for all of them. Text that needs more shows as much of itself
    /// as fits in them, cut at a grapheme boundary (within a word if need be), and an ellipsis ("…") where the last
    /// line ends, which is its left end in right-to-left text. Assistive technology still reads the whole text.
    /// </summary>
    public int MaxLines
    {
        get => _maxLines;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_maxLines == value) return;
            _maxLines = value;
            _fittedWidth = float.NaN;
            InvalidateText();
        }
    }

    /// <summary>
    /// The fewest lines the label takes room for; 0 (the default) for as many as its text has. Text with fewer lines
    /// keeps the room of the rest below it, each as tall as its last line, so labels with one, two or no lines of text
    /// stand as tall as each other: two-line titles over a grid of tiles keep what is under them level.
    /// </summary>
    public int MinLines
    {
        get => _minLines;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_minLines == value) return;
            _minLines = value;
            InvalidateMeasure();
        }
    }

    /// <summary>
    /// The laid-out text, once the label has been measured in an open window: its lines, runs and glyphs, for hit
    /// testing characters, carets and selection. Its text is <see cref="Text"/>, or what of it fits in
    /// <see cref="MaxLines"/> with an ellipsis. Don't change it; set the label's properties.
    /// </summary>
    public TextLayout? Layout => _layout;

    /// <summary>
    /// Whether the label, as last laid out, shows less than all its text, ending in an ellipsis, to keep to
    /// <see cref="MaxLines"/>.
    /// </summary>
    public bool IsTruncated { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        if (Prepare() is not { } layout) return Size.Zero;
        var wrap = _wrapping == TextWrapping.Wrap && float.IsFinite(available.Width);
        // Measured for the least it can be, words stay whole, unless the label may end in an ellipsis: then it can be as
        // narrow as that.
        Fit(layout, wrap ? available.Width : float.PositiveInfinity, wholeWords: IsMeasuringLeast && _maxLines == 0);
        if (!wrap) _naturalWidth = layout.Width;
        var height = layout.Height;
        var lines = layout.Lines;
        if (_minLines > lines.Length && lines.Length > 0) height += (_minLines - lines.Length) * lines[^1].Height;
        return new Size(layout.Width, height);
    }

    protected override void OnRender(DrawingContext context)
    {
        if (Prepare() is not { } layout) return;
        var content = ContentBounds;
        // Lines sit between the content's edges: wrapped text breaks at its width (lines that fit what was measured
        // fit it), and unwrapped text that fits is aligned in it; unwrapped text that doesn't runs past it.
        var fits = _wrapping == TextWrapping.Wrap || content.Width >= _naturalWidth;
        Fit(layout, fits ? content.Width : float.PositiveInfinity);
        layout.Alignment = _textAlignment;
        layout.Draw(context, content.Position, TextBrush);
    }

    /// <summary>The text's size, fitted to the width it is drawn at, as <see cref="OnRender"/> fits it.</summary>
    internal override Size? AuditedContentSize()
    {
        if (Prepare() is not { } layout || _content.Length == 0) return null;
        var content = ContentBounds;
        var fits = _wrapping == TextWrapping.Wrap || content.Width >= _naturalWidth;
        Fit(layout, fits ? content.Width : float.PositiveInfinity);
        return new Size(layout.Width, layout.Height);
    }

    internal override string AuditedContentName => "its text";

    internal override string AuditedContentAdvice => _wrapping == TextWrapping.NoWrap
        ? "; it doesn't wrap: give it room, let it wrap, or end it in an ellipsis (MaxLines)"
        : "; give it room, or keep it to fewer lines with an ellipsis (MaxLines)";

    private void InvalidateText()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>
    /// The width <paramref name="text"/> takes on one line in the label's style: for a control that shows one of several
    /// texts in the label at a time and keeps to the width of the widest (a combo box). Laid out in a layout of its own,
    /// kept for the next; 0 outside an open window.
    /// </summary>
    internal float WidthOf(string text)
    {
        if (Prepare() is null) return 0;
        var fonts = Window!.Fonts;
        if (_sizer is null || _sizer.Fonts != fonts) _sizer = new TextLayout(fonts);
        _sizer.MaxWidth = float.PositiveInfinity;
        _sizer.SetText(text, _style!);
        return _sizer.Width;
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
        var style = CurrentTextStyle();
        if (_textChanged || !ReferenceEquals(style, _style))
        {
            if (!ReferenceEquals(style, _style)) _weightedCount = 0;
            _style = style;
            Show(_layout, _content, cut: false);
            _textChanged = false;
            _fittedWidth = float.NaN;
        }
        return _layout;
    }

    /// <summary>
    /// Breaks the lines at <paramref name="width"/>, and keeps to <see cref="MaxLines"/>: when the text needs more, the
    /// layout holds as much of it as fits with an ellipsis after it. Done again only when the width, the text or its
    /// style changed, so drawing the same label again costs nothing.
    /// </summary>
    private void Fit(TextLayout layout, float width, bool wholeWords = false)
    {
        if (_fittedWidth.Equals(width) && _fittedWholeWords == wholeWords) return;
        _fittedWidth = width;
        _fittedWholeWords = wholeWords;
        layout.MaxWidth = width;
        layout.BreakWithinWords = !wholeWords;
        if (_showingCut) Show(layout, _content, cut: false);
        if (_maxLines == 0 || layout.Lines.Length <= _maxLines) return;

        // Where the text may be cut: at each grapheme boundary from the start of the last line allowed to the end of
        // the line after it, as the whole text breaks. The last line may take more than it did there (the start of a
        // word the next line began with, now cut short); it can't take all of the line after, which didn't fit.
        var lines = layout.Lines;
        var first = lines[_maxLines - 1].Start;
        var end = lines[_maxLines].End;
        var cuts = _cuts;
        cuts.Clear();
        cuts.Add(first);
        for (var cut = layout.GetNextGraphemeBoundary(first); cut <= end && cut > cuts[^1]; cut = layout.GetNextGraphemeBoundary(cut))
        {
            cuts.Add(cut);
        }
        // The longest that fits, found by halving: the more of the text it holds, the more lines it takes.
        var low = 0;
        var high = cuts.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            Show(layout, Shortened(cuts[middle]), cut: true);
            if (layout.Lines.Length <= _maxLines) low = middle;
            else high = middle - 1;
        }
        Show(layout, Shortened(cuts[low]), cut: true);
    }

    /// <summary>
    /// The text up to <paramref name="cut"/>, without the spaces or line breaks before it, and an ellipsis in the
    /// weight of what it follows.
    /// </summary>
    private TextBuilder Shortened(int cut)
    {
        _cut.CopyFrom(_content, _content.Span[..cut].TrimEnd().Length);
        _cut.AppendInSameWeight('\u2026');
        return _cut;
    }

    /// <summary>Puts <paramref name="text"/> in the layout: the whole text, or (<paramref name="cut"/>) a shortened one.</summary>
    private void Show(TextLayout layout, TextBuilder text, bool cut)
    {
        _showingCut = cut;
        IsTruncated = cut;
        var style = _style!;
        if (!text.HasWeights && _decoration == TextDecoration.None)
        {
            // A string given is laid out as it is; characters are copied into the layout's buffer.
            if (!cut && _string is not null) layout.SetText(_string, style);
            else layout.SetText(text.Span, style);
            return;
        }
        if (!text.HasWeights)
        {
            _styleRuns[0] = new TextStyleRun(0, style, Decoration: _decoration);
            layout.SetText(text.Span, _styleRuns.AsSpan(0, 1), default);
            return;
        }
        var weights = text.Weights;
        if (_styleRuns.Length < weights.Length) _styleRuns = new TextStyleRun[weights.Length];
        var count = 0;
        foreach (var weight in weights)
        {
            if (weight.Start >= text.Length) break;
            var runStyle = float.IsNaN(weight.Weight) ? style : Weighted(style, weight.Weight);
            if (count > 0 && ReferenceEquals(_styleRuns[count - 1].Style, runStyle)) continue;
            _styleRuns[count++] = new TextStyleRun(weight.Start, runStyle, Decoration: _decoration);
        }
        layout.SetText(text.Span, _styleRuns.AsSpan(0, count), default);
    }

    /// <summary>The label's style in <paramref name="weight"/>: made once for each weight while the style stays the same.</summary>
    private TextStyle Weighted(TextStyle style, float weight)
    {
        if (weight == style.Font.Weight) return style;
        for (var i = 0; i < _weightedCount; i++)
        {
            if (_weighted[i].Weight == weight) return _weighted[i].Style;
        }
        var font = style.Font;
        var weighted = new TextStyle(new FontDescription(font.Families, weight, font.Width, font.Style, font.ObliqueAngle, font.OpticalSizing, font.Variations),
            style.Size, style.Language);
        if (_weightedCount == _weighted.Length) Array.Resize(ref _weighted, Math.Max(2, _weighted.Length * 2));
        _weighted[_weightedCount++] = (weight, weighted);
        return weighted;
    }

    /// <summary>The size the text is set in without a <see cref="FontSize"/> of its own: the theme's.</summary>
    private protected virtual float DefaultFontSize(Theme theme) => theme.FontSize;

    /// <summary>
    /// The weight the text is set in without a <see cref="FontWeight"/> of its own: what the elements around it suggest
    /// (a button's words are a step heavier), else the font's.
    /// </summary>
    private protected virtual float DefaultFontWeight(FontDescription font) => InheritedFontWeight is var weight && !float.IsNaN(weight) ? weight : font.Weight;

    private TextStyle CurrentTextStyle()
    {
        var theme = Theme;
        var font = _font ?? theme.Font;
        var weight = float.IsNaN(_fontWeight) ? DefaultFontWeight(font) : _fontWeight;
        var size = float.IsNaN(_fontSize) ? DefaultFontSize(theme) : _fontSize;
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

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Text", ElementDetails.Quote(Text));
        details.Add("FontSize", ElementDetails.Number(FontSize));
        details.Add("FontWeight", ElementDetails.Number(FontWeight));
        details.Add("Wrapping", Wrapping.ToString());
        details.Add("TextAlignment", TextAlignment.ToString());
        details.Add("MaxLines", MaxLines == 0 ? "no limit" : ElementDetails.Number(MaxLines));
        if (MinLines > 0) details.Add("MinLines", ElementDetails.Number(MinLines));
        details.Add("Truncated", ElementDetails.Bool(IsTruncated));
    }
}
