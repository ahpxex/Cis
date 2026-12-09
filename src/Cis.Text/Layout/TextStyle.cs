namespace Cis.Text;

/// <summary>How a stretch of text is set: its font, its size, its language, and the font features turned on or off. Immutable.</summary>
public sealed class TextStyle : IEquatable<TextStyle>
{
    /// <param name="font">The families and style to choose faces by.</param>
    /// <param name="size">The em size in logical units (a point, at 1:1 scale), which also sets optical size and tracking.</param>
    /// <param name="language">
    /// The text's language, as a BCP 47 tag (<c>ja</c>, <c>zh-Hant</c>, <c>sr-Latn</c>), or empty for none: chooses the
    /// fonts to fall back on for Han characters, and the forms fonts give a language (their <c>locl</c> features).
    /// </param>
    /// <param name="features">
    /// OpenType features set for all of the text, over the shaper's defaults: <c>smcp</c> for small capitals, <c>onum</c>
    /// for old-style figures, <c>liga</c> 0 to turn ligatures off. A font without the feature sets the text as usual.
    /// For a tag given twice, the last wins.
    /// </param>
    public TextStyle(FontDescription font, float size, string language = "", IReadOnlyList<FontFeature>? features = null)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(language);
        if (!(size > 0) || !float.IsFinite(size)) throw new ArgumentOutOfRangeException(nameof(size), size, "A size is positive and finite.");
        Font = font;
        Size = size;
        Language = language;
        OpenTypeLanguage = OpenTypeLanguage.FromBcp47(language);
        LanguageTag = LanguageTags.Canonical(language);
        Features = features is null ? [] : [.. features];
        FeatureSettings = new FeatureSetting[Features.Count];
        for (var i = 0; i < Features.Count; i++)
        {
            var feature = Features[i];
            if (feature.Tag is not { Length: 4 } tag || tag.Any(c => c is < ' ' or > '~'))
            {
                throw new ArgumentException($"{feature} isn't a four-character OpenType feature tag.", nameof(features));
            }
            ArgumentOutOfRangeException.ThrowIfNegative(feature.Value, nameof(features));
            FeatureSettings[i] = new FeatureSetting(Tags.Make(tag), feature.Value);
        }
    }

    public FontDescription Font { get; }

    public float Size { get; }

    public string Language { get; }

    public IReadOnlyList<FontFeature> Features { get; }

    /// <summary><see cref="Features"/> as the shaper takes them.</summary>
    internal FeatureSetting[] FeatureSettings { get; }

    /// <summary>The language systems <see cref="Language"/> picks in fonts.</summary>
    internal OpenTypeLanguage OpenTypeLanguage { get; }

    /// <summary><see cref="Language"/> in HarfBuzz's canonical form, which Apple's <c>morx</c> tables match their languages against; null for none.</summary>
    internal string? LanguageTag { get; }

    public bool Equals(TextStyle? other) =>
        other is not null && (ReferenceEquals(this, other) ||
            (Size == other.Size && Language == other.Language && Font.Equals(other.Font) && Features.SequenceEqual(other.Features)));

    public override bool Equals(object? obj) => Equals(obj as TextStyle);

    public override int GetHashCode() => HashCode.Combine(Font, Size, Language, Features.Count);

    public override string ToString() =>
        $"{Font} {Size}{(Language.Length > 0 ? " " + Language : "")}{(Features.Count > 0 ? " " + string.Join(' ', Features) : "")}";
}

/// <summary>An OpenType feature (a four-character tag, as <c>smcp</c>) set to a value: 0 off, 1 on, more for an alternate's number.</summary>
public readonly record struct FontFeature(string Tag, int Value = 1)
{
    public override string ToString() => Value == 1 ? Tag : $"{Tag}={Value}";
}

/// <summary>
/// A style from <see cref="Start"/> (a UTF-16 offset) up to the next run's start, or the end of the text, with how it
/// is painted: <see cref="Paint"/> picks its brush from the palette the layout is drawn with, so the colors can change
/// (a theme, a link visited) without the text being laid out again, and <see cref="Decoration"/> adds lines.
/// </summary>
/// <param name="Paint">The index of the brush in the palette given to <see cref="TextLayout.Draw(Cis.Graphics.DrawingContext, Cis.Point, System.ReadOnlySpan{Cis.Graphics.Brush})"/>; not negative.</param>
/// <param name="BaselineShift">
/// How far the text is raised above the line's baseline, in logical units (lowered when negative), as a superscript
/// or subscript is; the line is made tall enough for it.
/// </param>
public readonly record struct TextStyleRun(int Start, TextStyle Style, int Paint = 0, TextDecoration Decoration = TextDecoration.None,
    float BaselineShift = 0);

/// <summary>Lines drawn with text, in its brush, at the positions and thicknesses its font gives.</summary>
[Flags]
public enum TextDecoration : byte
{
    None = 0,

    Underline = 1,

    Strikethrough = 2,
}

/// <summary>The direction of a layout's paragraphs.</summary>
public enum ParagraphDirection
{
    /// <summary>Each paragraph's from its first strong character (left to right if it has none), as UAX #9 says.</summary>
    Auto,

    LeftToRight,

    RightToLeft,
}

/// <summary>Where lines sit between the layout's edges.</summary>
public enum TextAlignment
{
    /// <summary>At the edge a paragraph starts from: left for left-to-right text, right for right-to-left.</summary>
    Start,

    /// <summary>At the edge a paragraph ends at.</summary>
    End,

    Left,

    Right,

    Center,

    /// <summary>
    /// Filling the width: the spaces between words widened (and the gaps after Chinese, Japanese and Korean
    /// characters, which have none) evenly. A paragraph's last line, a line that ends at a line separator, and a line
    /// with no such gap sit at the start, as does every line when the width is infinite.
    /// </summary>
    Justify,
}

/// <summary>
/// A line of a <see cref="TextLayout"/>: the text it holds, where it sits, and its runs (in <see cref="TextLayout.Runs"/>,
/// from <see cref="RunStart"/>, left to right).
/// </summary>
/// <param name="Start">The UTF-16 offset of the line's first character.</param>
/// <param name="End">
/// The offset after its last, including the spaces and the line or paragraph separator it ends with.
/// </param>
/// <param name="Top">The top of the line, in logical units from the layout's top.</param>
/// <param name="Baseline">Where the line's glyphs stand, from the layout's top.</param>
/// <param name="Height">The line's height: the largest ascent, descent and line gap of its fonts.</param>
/// <param name="Left">Where the line's text starts, from the layout's left edge; spaces at its end hang past it.</param>
/// <param name="Width">The width of the line's text, without the spaces at its end.</param>
/// <param name="RunStart">The line's first run in <see cref="TextLayout.Runs"/>.</param>
/// <param name="RunCount">How many runs the line has.</param>
/// <param name="ParagraphLevel">The bidi level of the line's paragraph: 0 left to right, 1 right to left.</param>
public readonly record struct TextLine(int Start, int End, float Top, float Baseline, float Height, float Left, float Width,
    int RunStart, int RunCount, byte ParagraphLevel)
{
    public bool IsRightToLeft => (ParagraphLevel & 1) == 1;
}

/// <summary>
/// Glyphs of one typeface, size and bidi level, left to right on a line: <see cref="TextLayout.Glyphs"/> from
/// <see cref="GlyphStart"/>, placed from the run's origin, which is <see cref="X"/> along the line's baseline.
/// </summary>
/// <param name="Typeface">The typeface, or null for a run that draws nothing (a tab).</param>
/// <param name="X">The run's left edge, from the layout's left edge.</param>
/// <param name="Width">The run's advance.</param>
/// <param name="Start">The UTF-16 offset of the run's first character.</param>
/// <param name="End">The offset after its last.</param>
/// <param name="BidiLevel">The run's bidi level: odd for right to left, whose glyphs run from <see cref="End"/> back to <see cref="Start"/>.</param>
/// <param name="Paint">The palette index of its style run (see <see cref="TextStyleRun.Paint"/>).</param>
/// <param name="Decoration">The lines drawn with it.</param>
/// <param name="BaselineShift">How far it is raised above the line's baseline (see <see cref="TextStyleRun.BaselineShift"/>).</param>
public readonly record struct TextLayoutRun(Typeface? Typeface, float FontSize, int GlyphStart, int GlyphCount, float X, float Width,
    int Start, int End, byte BidiLevel, int Paint, TextDecoration Decoration, float BaselineShift)
{
    public bool IsRightToLeft => (BidiLevel & 1) == 1;
}

/// <summary>
/// Something set in a line of text as if it were a character (an image, as an illustration's small initial), at
/// <see cref="Offset"/>, where the text holds U+FFFC OBJECT REPLACEMENT CHARACTER (with no mark after it): a box <see cref="Width"/> wide and
/// <see cref="Height"/> tall, standing on the baseline but for <see cref="Descent"/> below it. The layout places it,
/// and the caller draws it (see <see cref="TextLayout.ObjectPlacements"/>).
/// </summary>
public readonly record struct InlineObject(int Offset, float Width, float Height, float Descent = 0);

/// <summary>Where object <see cref="Index"/> (of those the text was set with) is: on line <see cref="Line"/>, in <see cref="Bounds"/>, from the layout's top left.</summary>
public readonly record struct InlineObjectPlacement(int Index, int Line, Rect Bounds);
