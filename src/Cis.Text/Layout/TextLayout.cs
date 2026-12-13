using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// Text laid out in lines: split into paragraphs, ordered by the bidirectional algorithm (UAX #9), split into runs of
/// one script and one font (falling back, per grapheme cluster, along the style's <see cref="FontLibrary"/> chain),
/// shaped, broken into lines where UAX #14 allows (or between grapheme clusters where a word alone is too wide), and
/// placed: each line's runs in display order, aligned between the layout's edges, and stacked by their fonts'
/// metrics. Glyphs keep the UTF-16 offset of the text they came from, and runs their bidi level, for carets and
/// selection.
/// </summary>
/// <remarks>
/// <para>
/// Work is done when results are first read after a change, in two tiers: setting text, styles or direction shapes the
/// text again; setting the width or alignment only breaks the shaped text into lines again. A line that ends or
/// starts inside a run where the shaper says breaking changes the glyphs (an Arabic join across it, a kerned pair, a
/// ligature) is shaped again on its own, as HarfBuzz's flags for that require, so each line is what shaping its text
/// alone (with the text around it as context) gives.
/// </para>
/// <para>
/// Buffers are kept and reused: laying out text no longer than before allocates nothing, and nor does breaking it
/// again at another width; the shaper and the bidi algorithm's buffers are shared by the layouts of a thread.
/// Drawing makes a <see cref="GlyphRun"/> for a run the first time it draws it after the lines are laid
/// out, and keeps it (a scene holds glyph runs for its render thread), so drawing an unchanged layout again allocates
/// nothing; a run whose glyphs come out the same when the lines are broken again (at a width that moves no break, or
/// in another alignment) keeps its glyph run too. Drawn with a context that recycles, the runs it makes are recycled
/// ones and those it stops drawing go back, so drawing other lines allocates nothing either. Not thread-safe: one
/// thread at a time uses a layout.
/// </para>
/// <para>
/// Spaces at the end of a line hang: they don't count toward its width or its alignment, and extend past its text in
/// the paragraph's direction. A tab advances to the next multiple of eight spaces of its font from the line's start
/// (the next but one if that is less than half a space away), as CSS sets tabs. Line and paragraph separators end
/// their lines and draw nothing; text that ends with one has an empty line after it, for a caret.
/// </para>
/// </remarks>
public sealed partial class TextLayout
{
    /// <summary>How far past the width a line may run and still fit, for rounding in sums of advances.</summary>
    private const float Tolerance = 1e-3f;

    /// <summary>How much of an item a line starting where breaking isn't safe shapes again at first.</summary>
    private const int HeadChunk = 32;

    private const byte ClusterStart = 1;
    private const byte UnsafeToBreak = 2;

    [ThreadStatic]
    private static LayoutContext? s_context;

    // The text: a string given (and that string), or characters copied into the layout's own buffer (its string made
    // the first time it is asked for).
    private ReadOnlyMemory<char> _text = ReadOnlyMemory<char>.Empty;
    private string? _textString = "";
    private char[] _ownText = [];
    private TextStyleRun[] _styles = [];
    private int _styleCount;
    private InlineObject[] _objects = [];
    private int _objectCount;
    private ParagraphDirection _direction;
    private float _maxWidth = float.PositiveInfinity;
    private TextAlignment _alignment;
    private float _lineHeight;
    private float _firstLineIndent;
    private bool _hyphenation;
    private bool _breakWithinWords = true;
    private int _maxLines;
    private bool _shaped;
    private bool _broken;

    // The shaped text: paragraphs, items, and per UTF-16 unit, its bidi class, level, item, advance and flags.
    private Paragraph[] _paragraphs = [];
    private int _paragraphCount;
    private BidiClass[] _classes = [];
    private bool[] _trail = [];
    private byte[] _levels = [];
    private LineBreakOpportunity[] _breaks = [];
    private Item[] _items = [];
    private int _itemCount;
    private int[] _unitItems = [];
    private ShapedGlyph[] _shapedGlyphs = [];
    private int _shapedCount;
    private float[] _advances = [];
    private byte[] _flags = [];

    // The lines.
    private float[] _work = [];
    // How wide the line being broken may be: the width, less the indent of a paragraph's first line.
    private float _lineLimit;
    // Whether the line just found ends inside a word (or at a soft hyphen), to draw a hyphen there; and how many lines
    // in a row before it did, which hyphenation keeps to two.
    private bool _lineHyphenated;
    private int _hyphenatedInRow;
    private TextLine[] _lines = [];
    private int _lineCount;
    // Whether the text needed more than MaxLines lines, so the last ends in an ellipsis and the rest isn't shown.
    private bool _truncated;
    // Where the text shown stops while the line cut short is being set: shaping sees no context past it, as the text
    // after is gone (an Arabic letter before the ellipsis takes its final form). The text's length otherwise.
    private int _shownEnd = int.MaxValue;
    // The end of a line cut short, with the ellipsis after it where they are shaped together (see ShapeEnd).
    private char[] _endText = [];
    private TextLayoutRun[] _runs = [];
    private int _runCount;
    private GlyphPlacement[] _glyphs = [];
    private float[] _glyphAdvances = [];
    private int[] _glyphClusters = [];
    private int _glyphCount;
    private GlyphRun?[] _glyphRuns = [];
    private InlineObjectPlacement[] _placements = [];
    private int _placementCount;
    // The glyph runs drawn before the lines were last broken, by their runs' starts, for runs that come out the same;
    // null once taken again.
    private int[] _drawnStarts = [];
    private GlyphRun?[] _drawnRuns = [];
    private int _drawnCount;
    // The recycler of the context last drawn with, whose producer's scenes may hold the runs kept.
    private Recycler? _recycler;
    private float _width;
    private float _height;

    public TextLayout(FontLibrary fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        Fonts = fonts;
    }

    public FontLibrary Fonts { get; }

    /// <summary>
    /// The text. For text given as characters (<see cref="SetText(ReadOnlySpan{char}, TextStyle)"/>) this makes a
    /// string the first time it is asked for after each change; <see cref="TextSpan"/> reads it without one.
    /// </summary>
    public string Text => _textString ??= new string(_text.Span);

    /// <summary>The text, as the layout holds it: valid until the text is next set.</summary>
    public ReadOnlySpan<char> TextSpan => _text.Span;

    /// <summary>The styles of the text, each from its start up to the next one's.</summary>
    public ReadOnlySpan<TextStyleRun> Styles => _styles.AsSpan(0, _styleCount);

    public ParagraphDirection Direction
    {
        get => _direction;
        set
        {
            // A range check, not Enum.IsDefined: that reads the enum's metadata through a cache the runtime may drop at
            // any collection, so a setter called every frame would allocate after one.
            if (value is < ParagraphDirection.Auto or > ParagraphDirection.RightToLeft) throw new ArgumentOutOfRangeException(nameof(value), value, null);
            if (value == _direction) return;
            _direction = value;
            _shaped = false;
        }
    }

    /// <summary>The width lines break at, in logical units; infinite (the default) for lines only at separators.</summary>
    public float MaxWidth
    {
        get => _maxWidth;
        set
        {
            if (!(value >= 0)) throw new ArgumentOutOfRangeException(nameof(value), value, "A width is not negative.");
            if (value == _maxWidth) return;
            _maxWidth = value;
            _broken = false;
        }
    }

    /// <summary>
    /// Where lines sit between the edges: those of <see cref="MaxWidth"/> when it is finite, else of the widest line.
    /// </summary>
    public TextAlignment Alignment
    {
        get => _alignment;
        set
        {
            // A range check, not Enum.IsDefined (see Direction).
            if (value is < TextAlignment.Start or > TextAlignment.Justify) throw new ArgumentOutOfRangeException(nameof(value), value, null);
            if (value == _alignment) return;
            _alignment = value;
            _broken = false;
        }
    }

    /// <summary>
    /// How tall lines are, as a multiple of each run's font size (as CSS's <c>line-height: 1.5</c>): the space past a
    /// run's ascent and descent is split above and below it, and the line is as tall as the runs need. 0 (the default)
    /// for the fonts' own height: the largest ascent, descent and line gap.
    /// </summary>
    public float LineHeight
    {
        get => _lineHeight;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A line height is finite and not negative.");
            if (value == _lineHeight) return;
            _lineHeight = value;
            _broken = false;
        }
    }

    /// <summary>
    /// How far each paragraph's first line is set in from the edge it starts from (left for left-to-right text, as
    /// CSS's <c>text-indent</c>), in logical units; negative to hang it out past the edge. The line breaks that much
    /// narrower (or wider), and aligns in what is left.
    /// </summary>
    public float FirstLineIndent
    {
        get => _firstLineIndent;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "An indent is finite.");
            if (value == _firstLineIndent) return;
            _firstLineIndent = value;
            _broken = false;
        }
    }

    /// <summary>
    /// Whether words may break across lines with a hyphen where their language's patterns allow it (see
    /// <see cref="Hyphenator"/>): a word that doesn't fit at the end of a line breaks at the last such place that fits
    /// with the hyphen, which is drawn at the line's end in the word's font. No more than two lines in a row end so, but
    /// where a word fits on no line.
    /// Text in a language without patterns doesn't break. Whether or not this is set, a soft hyphen (U+00AD) in the
    /// text shows as a hyphen where a line breaks at it, and only there.
    /// </summary>
    public bool Hyphenation
    {
        get => _hyphenation;
        set
        {
            if (value == _hyphenation) return;
            _hyphenation = value;
            _broken = false;
        }
    }

    /// <summary>
    /// Whether a word too long for its line breaks between grapheme clusters to fit (as CSS's
    /// <c>overflow-wrap: break-word</c>); true by default. False keeps it whole, running past <see cref="MaxWidth"/>:
    /// at a width of 0 the lines are then as narrow as the text can be set without breaking a word, and the widest is
    /// its least width (CSS's min-content width). Hyphenation and soft hyphens still break words where they may.
    /// </summary>
    public bool BreakWithinWords
    {
        get => _breakWithinWords;
        set
        {
            if (value == _breakWithinWords) return;
            _breakWithinWords = value;
            _broken = false;
        }
    }

    /// <summary>
    /// The most lines the text is set in: 0 (the default) for as many as it takes. Text that takes more ends the last
    /// line allowed with an ellipsis ("…"), after as much of the text from the line's start as fits with it, cut at a
    /// grapheme cluster boundary (within a word if need be, as far as it fits, even where the whole text broke before
    /// it) and without the spaces before it; the text after the cut is in no line (<see cref="IsTruncated"/>). The
    /// ellipsis is set in the style of the text before it, in its font where that has one (else the first font of the
    /// style's chain that does), at the paragraph's level, so it is at the end the paragraph runs to. Changing this
    /// breaks the lines again but doesn't shape the text again, and finding the cut doesn't either (but for the item
    /// it falls in, where cutting there changes its glyphs, as a line's end does).
    /// </summary>
    /// <remarks>
    /// Positions after the cut are in no line: carets and hit tests treat them as at the end of the last line.
    /// </remarks>
    public int MaxLines
    {
        get => _maxLines;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value == _maxLines) return;
            _maxLines = value;
            _broken = false;
        }
    }

    /// <summary>Whether the text takes more than <see cref="MaxLines"/> lines, so the last ends in an ellipsis and the rest isn't shown.</summary>
    public bool IsTruncated
    {
        get
        {
            Update();
            return _truncated;
        }
    }

    /// <summary>The lines, top to bottom; always at least one.</summary>
    public ReadOnlySpan<TextLine> Lines
    {
        get
        {
            Update();
            return _lines.AsSpan(0, _lineCount);
        }
    }

    /// <summary>The runs of every line, each line's left to right.</summary>
    public ReadOnlySpan<TextLayoutRun> Runs
    {
        get
        {
            Update();
            return _runs.AsSpan(0, _runCount);
        }
    }

    /// <summary>
    /// The glyphs of every run (a run's from its <see cref="TextLayoutRun.GlyphStart"/>, left to right), each placed
    /// from its run's origin, y down from the baseline.
    /// </summary>
    public ReadOnlySpan<GlyphPlacement> Glyphs
    {
        get
        {
            Update();
            return _glyphs.AsSpan(0, _glyphCount);
        }
    }

    /// <summary>The advance of each glyph of <see cref="Glyphs"/>.</summary>
    public ReadOnlySpan<float> GlyphAdvances
    {
        get
        {
            Update();
            return _glyphAdvances.AsSpan(0, _glyphCount);
        }
    }

    /// <summary>
    /// The UTF-16 offset of the first character each glyph of <see cref="Glyphs"/> came from (several glyphs of a
    /// character, or one glyph of several characters, share it).
    /// </summary>
    public ReadOnlySpan<int> GlyphClusters
    {
        get
        {
            Update();
            return _glyphClusters.AsSpan(0, _glyphCount);
        }
    }

    /// <summary>Where each inline object the text was set with is, in the order they were given.</summary>
    public ReadOnlySpan<InlineObjectPlacement> ObjectPlacements
    {
        get
        {
            Update();
            return _placements.AsSpan(0, _placementCount);
        }
    }

    /// <summary>The objects the text was set with.</summary>
    public ReadOnlySpan<InlineObject> Objects => _objects.AsSpan(0, _objectCount);

    /// <summary>The width of the widest line's text, with its indent if it is a first line.</summary>
    public float Width
    {
        get
        {
            Update();
            return _width;
        }
    }

    /// <summary>The height of all the lines.</summary>
    public float Height
    {
        get
        {
            Update();
            return _height;
        }
    }

    /// <summary>Sets text in one style.</summary>
    public void SetText(string text, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        SetText(text, [new TextStyleRun(0, style)]);
    }

    /// <summary>
    /// Sets text in one style, given as characters, which the layout copies into a buffer of its own (kept and grown
    /// as needed, so setting text of the same length again allocates nothing): the caller may change or reuse them
    /// afterwards.
    /// </summary>
    public void SetText(ReadOnlySpan<char> text, TextStyle style)
    {
        ArgumentNullException.ThrowIfNull(style);
        SetText(text, [new TextStyleRun(0, style)], default);
    }

    /// <summary>
    /// Sets text in several styles with objects set in its lines (as
    /// <see cref="SetText(string, ReadOnlySpan{TextStyleRun}, ReadOnlySpan{InlineObject})"/>), given as characters the
    /// layout copies into a buffer of its own (see <see cref="SetText(ReadOnlySpan{char}, TextStyle)"/>).
    /// </summary>
    public void SetText(ReadOnlySpan<char> text, ReadOnlySpan<TextStyleRun> styles, ReadOnlySpan<InlineObject> objects)
    {
        Check(text, styles, objects);
        // The characters may be the layout's own (its TextSpan): grown into a new buffer, they are copied from the old.
        if (_ownText.Length < text.Length)
        {
            var grown = new char[Math.Max(text.Length, _ownText.Length * 2)];
            text.CopyTo(grown);
            _ownText = grown;
        }
        else
        {
            text.CopyTo(_ownText);
        }
        Set(_ownText.AsMemory(0, text.Length), null, styles, objects);
    }

    /// <summary>
    /// Sets text in several styles: the first starts at 0, and each starts after the one before. Each style run is
    /// shaped apart from the others (as text in different fonts is), so a run's paint or decoration is never part of a
    /// ligature with the text beside it.
    /// </summary>
    public void SetText(string text, ReadOnlySpan<TextStyleRun> styles) => SetText(text, styles, default);

    /// <summary>
    /// Sets text in several styles (as <see cref="SetText(string, ReadOnlySpan{TextStyleRun})"/>), with objects set in
    /// its lines: each at a U+FFFC in the text that is a grapheme cluster alone (no mark follows it), in order. A
    /// U+FFFC no object is at is a character as any other.
    /// </summary>
    public void SetText(string text, ReadOnlySpan<TextStyleRun> styles, ReadOnlySpan<InlineObject> objects)
    {
        ArgumentNullException.ThrowIfNull(text);
        Check(text, styles, objects);
        Set(text.AsMemory(), text, styles, objects);
    }

    private static void Check(ReadOnlySpan<char> text, ReadOnlySpan<TextStyleRun> styles, ReadOnlySpan<InlineObject> objects)
    {
        for (var i = 0; i < objects.Length; i++)
        {
            var o = objects[i];
            if (o.Offset < 0 || o.Offset >= text.Length || text[o.Offset] != '\uFFFC' || (i > 0 && o.Offset <= objects[i - 1].Offset) ||
                Graphemes.NextBoundary(text, o.Offset) != o.Offset + 1)
            {
                throw new ArgumentException("Each object is at a U+FFFC in the text that is a grapheme cluster alone, after the one before.", nameof(objects));
            }
            if (!(o.Width >= 0) || !float.IsFinite(o.Width) || !(o.Height >= 0) || !float.IsFinite(o.Height) || !(o.Descent >= 0) || o.Descent > o.Height)
            {
                throw new ArgumentException("An object's size is finite and not negative, and its descent within its height.", nameof(objects));
            }
        }
        if (styles.IsEmpty || styles[0].Start != 0) throw new ArgumentException("The first style starts at 0.", nameof(styles));
        for (var i = 0; i < styles.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(styles[i].Style, nameof(styles));
            if (styles[i].Paint < 0) throw new ArgumentException("A paint is an index into a palette: not negative.", nameof(styles));
            if (!float.IsFinite(styles[i].BaselineShift)) throw new ArgumentException("A baseline shift is finite.", nameof(styles));
            if (i > 0 && (styles[i].Start <= styles[i - 1].Start || styles[i].Start >= text.Length))
            {
                throw new ArgumentException("Each style starts after the one before, inside the text.", nameof(styles));
            }
        }
    }

    private void Set(ReadOnlyMemory<char> text, string? asString, ReadOnlySpan<TextStyleRun> styles, ReadOnlySpan<InlineObject> objects)
    {
        _text = text;
        _textString = asString;
        Grow(ref _styles, styles.Length);
        styles.CopyTo(_styles);
        _styleCount = styles.Length;
        Grow(ref _objects, objects.Length);
        objects.CopyTo(_objects);
        _objectCount = objects.Length;
        _shaped = false;
    }

    /// <summary>
    /// Draws the text with its top left corner at <paramref name="origin"/>, all of it in <paramref name="brush"/>
    /// whatever its paints. The glyph runs are made on the first draw after a change (or kept from before it, for runs
    /// it left the same) and kept.
    /// </summary>
    /// <remarks>
    /// With a context that has a <see cref="DrawingContext.Recycler"/>, runs are made with it, and those drawn before
    /// that the new lines don't have are released to it as the draw ends: by then only display lists recorded before
    /// hold them. So draw the layout into one display list at a time, recorded again each time the layout is drawn,
    /// and don't draw an earlier list after the frame it was replaced in. A context with another recycler (or none) is
    /// another producer's, whose scenes the runs kept so far may be in: the layout leaves those to the garbage
    /// collector and makes new ones.
    /// </remarks>
    public void Draw(DrawingContext context, Point origin, Brush brush)
    {
        Update();
        DrawLines(context, origin, default, brush, 0, _lineCount);
        ReleaseStaleRuns(context);
    }

    /// <summary>
    /// Draws the text with its top left corner at <paramref name="origin"/>, each run in the brush of
    /// <paramref name="palette"/> its paint picks (see <see cref="Draw(DrawingContext, Point, Brush)"/> for the glyph runs).
    /// </summary>
    /// <exception cref="ArgumentException">A run's paint is past the end of the palette.</exception>
    public void Draw(DrawingContext context, Point origin, ReadOnlySpan<Brush> palette)
    {
        Update();
        DrawLines(context, origin, palette, null, 0, _lineCount);
        ReleaseStaleRuns(context);
    }

    /// <summary>
    /// Draws <paramref name="count"/> lines from <paramref name="first"/>, where they are in the layout, with its top
    /// left corner at <paramref name="origin"/>, as <see cref="Draw(DrawingContext, Point, ReadOnlySpan{Brush})"/> does:
    /// for a layout split across pages, or scrolled partly out of view. Glyph runs of the lines not drawn are kept.
    /// </summary>
    /// <remarks>
    /// Drawn this way, a layout may be in several display lists at once (the end of a paragraph on one page, the rest
    /// on the next), and a range drawn after the lines are broken again may reuse the glyph runs of text another range
    /// held before. So nothing is released here: once a frame's ranges are all drawn, call
    /// <see cref="FinishDrawing"/>, which releases the runs none of them took. Lists recorded before the lines were
    /// broken again may hold those: record again every list the layout is in before drawing it in a later frame.
    /// Finishing after each list's ranges instead (where nothing runs once a frame's lists are all recorded) is as
    /// safe, since only those earlier lists hold what it releases; the lists recorded after it in the frame just make
    /// new runs where they could have taken over released ones.
    /// </remarks>
    public void Draw(DrawingContext context, Point origin, ReadOnlySpan<Brush> palette, int first, int count)
    {
        Update();
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (first + count > _lineCount) throw new ArgumentOutOfRangeException(nameof(count), count, $"The layout has {_lineCount} lines.");
        DrawLines(context, origin, palette, null, first, count);
    }

    /// <summary>
    /// Releases, to the context's recycler, the glyph runs kept from before the lines were last broken that no draw
    /// since has taken again: call it after a frame's ranged draws (see
    /// <see cref="Draw(DrawingContext, Point, ReadOnlySpan{Brush}, int, int)"/>), with the same context. Drawing the
    /// whole layout does this itself.
    /// </summary>
    public void FinishDrawing(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(context.Recycler, _recycler))
        {
            // Another producer's runs aren't this context's to release.
            ForgetGlyphRuns();
            _recycler = context.Recycler;
            return;
        }
        ReleaseStaleRuns(context);
    }

    private void DrawLines(DrawingContext context, Point origin, ReadOnlySpan<Brush> palette, Brush? only, int first, int count)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!ReferenceEquals(context.Recycler, _recycler))
        {
            ForgetGlyphRuns();
            _recycler = context.Recycler;
        }
        for (var l = first; l < first + count; l++)
        {
            var line = _lines[l];
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
            {
                var run = _runs[r];
                Brush brush;
                if (only is { } single) brush = single;
                else if (run.Paint < palette.Length) brush = palette[run.Paint];
                else throw new ArgumentException($"A run is in paint {run.Paint}, past the palette's {palette.Length} brushes.", nameof(palette));
                if (run.Decoration != TextDecoration.None && run.Typeface is not null) DrawDecoration(context, origin, line, run, brush);
                if (run.Typeface is null || run.GlyphCount == 0) continue;
                var glyphRun = _glyphRuns[r] ??= TakeDrawnRun(run) ?? context.CreateGlyphRun(run.Typeface, run.FontSize, _glyphs.AsSpan(run.GlyphStart, run.GlyphCount));
                context.DrawGlyphRun(glyphRun, new Point(origin.X + run.X, origin.Y + line.Baseline - run.BaselineShift), brush);
            }
        }
    }

    /// <summary>Releases the runs drawn before the lines were broken again that the lines no longer have.</summary>
    private void ReleaseStaleRuns(DrawingContext context)
    {
        for (var i = 0; i < _drawnCount; i++)
        {
            if (_drawnRuns[i] is { } stale) context.Release(stale);
        }
        _drawnRuns.AsSpan(0, _drawnCount).Clear();
        _drawnCount = 0;
    }

    /// <summary>
    /// Draws a run's lines, at its font's positions and thicknesses, over the part of it inside the line's text: not
    /// under the spaces that hang past its end.
    /// </summary>
    private static void DrawDecoration(DrawingContext context, Point origin, in TextLine line, in TextLayoutRun run, Brush brush)
    {
        var left = Math.Max(run.X, line.Left);
        var right = Math.Min(run.X + run.Width, line.Left + line.Width);
        if (!(right > left)) return;
        var metrics = run.Typeface!.Metrics;
        var scale = run.FontSize / metrics.UnitsPerEm;
        var baseline = origin.Y + line.Baseline - run.BaselineShift;
        // Positions are y-up from the baseline, to the top of the stroke.
        if ((run.Decoration & TextDecoration.Underline) != 0)
        {
            context.FillRectangle(new Rect(origin.X + left, baseline - metrics.UnderlinePosition * scale, right - left,
                Math.Max(metrics.UnderlineThickness * scale, 0)), brush);
        }
        if ((run.Decoration & TextDecoration.Strikethrough) != 0)
        {
            context.FillRectangle(new Rect(origin.X + left, baseline - metrics.StrikeoutPosition * scale, right - left,
                Math.Max(metrics.StrikeoutThickness * scale, 0)), brush);
        }
    }

    /// <summary>Drops the glyph runs kept, without releasing them anywhere: the next draw makes new ones.</summary>
    private void ForgetGlyphRuns()
    {
        _glyphRuns.AsSpan(0, _runCount).Clear();
        _drawnRuns.AsSpan(0, _drawnCount).Clear();
        _drawnCount = 0;
    }

    /// <summary>Whether every run is shaped again rather than cut from its item's glyphs (to test that cutting is sound).</summary>
    internal bool ReshapeEveryRun { get; set; }

    /// <summary>How many UTF-16 units have been shaped (to test that the work done is in proportion to the text).</summary>
    internal long ShapedUnits { get; private set; }

    /// <summary>How many advances have been read in breaking lines (to test that the work done is in proportion to the text).</summary>
    internal long MeasuredUnits { get; private set; }

    private void Update()
    {
        if (!_shaped)
        {
            if (_styleCount == 0) throw new InvalidOperationException("The layout has no text: call SetText first.");
            Shape();
            _shaped = true;
            _broken = false;
        }
        if (!_broken)
        {
            BreakLines();
            _broken = true;
        }
    }

    private static LayoutContext Context => s_context ??= new LayoutContext();

    // ---- Shaping the text ----

    private void Shape()
    {
        var context = Context;
        var text = _text.Span;
        var n = text.Length;
        // Sized for this text; buffers a much longer text left (see TextBuffers) are given up. Paragraphs, items and
        // glyphs number at most about one per unit; their counts start over here, so nothing reads the old ones.
        TextBuffers.Fit(ref _classes, n);
        TextBuffers.Fit(ref _trail, n);
        TextBuffers.Fit(ref _levels, n);
        TextBuffers.Fit(ref _breaks, n + 1);
        TextBuffers.Fit(ref _unitItems, n);
        TextBuffers.Fit(ref _advances, n);
        TextBuffers.Fit(ref _flags, n);
        context.GrowUnits(n);
        _advances.AsSpan(0, n).Clear();
        _flags.AsSpan(0, n).Clear();
        LineBreaker.Find(text, _breaks.AsSpan(0, n + 1));
        _paragraphCount = 0;
        _itemCount = 0;
        _shapedCount = 0;
        TextBuffers.Trim(ref _paragraphs, n);
        TextBuffers.Trim(ref _items, n);
        TextBuffers.Trim(ref _shapedGlyphs, n);

        var direction = _direction switch
        {
            ParagraphDirection.LeftToRight => BidiDirection.LeftToRight,
            ParagraphDirection.RightToLeft => BidiDirection.RightToLeft,
            _ => BidiDirection.Auto,
        };
        for (var start = 0; start < n;)
        {
            var end = start + BidiParagraph.ParagraphLength(text[start..]);
            var bidi = context.Bidi;
            bidi.Resolve(text[start..end], direction);
            bidi.Classes.CopyTo(_classes.AsSpan(start));
            bidi.Trail.CopyTo(_trail.AsSpan(start));
            bidi.Levels.CopyTo(_levels.AsSpan(start));
            var contentEnd = end;
            if (_classes[end - 1] == BidiClass.B) contentEnd = end >= start + 2 && text[end - 2] == '\r' && text[end - 1] == '\n' ? end - 2 : end - 1;
            var paragraph = new Paragraph(start, contentEnd, end, bidi.ParagraphLevel);
            Itemize(context, paragraph);
            Grow(ref _paragraphs, _paragraphCount + 1);
            _paragraphs[_paragraphCount++] = paragraph;
            start = end;
        }
        // Empty text, or text ending with a separator, ends with an empty paragraph, for a caret: in the direction set,
        // or else in the paragraph before's.
        if (n == 0 || _classes[n - 1] == BidiClass.B)
        {
            var level = _direction switch
            {
                ParagraphDirection.LeftToRight => (byte)0,
                ParagraphDirection.RightToLeft => (byte)1,
                _ => _paragraphCount > 0 ? _paragraphs[_paragraphCount - 1].Level : (byte)0,
            };
            Grow(ref _paragraphs, _paragraphCount + 1);
            _paragraphs[_paragraphCount++] = new Paragraph(n, n, n, level);
        }

        for (var i = 0; i < _itemCount; i++) ShapeItem(context, i);
    }

    /// <summary>
    /// Splits a paragraph into items, each of one script, bidi level, style and face: the face from the style's chain
    /// for each grapheme cluster. Separators and tabs are items of their own, which aren't shaped.
    /// </summary>
    private void Itemize(LayoutContext context, in Paragraph paragraph)
    {
        var text = _text.Span.Slice(paragraph.Start, paragraph.End - paragraph.Start);
        var styles = Styles;
        var style = StyleAt(paragraph.Start);
        FontLibrary.FontChain? chain = null;
        var chainStyle = -1;
        var previous = -1;
        for (var g = 0; g < text.Length;)
        {
            var end = Graphemes.NextBoundary(text, g);
            var unit = paragraph.Start + g;
            while (style + 1 < styles.Length && styles[style + 1].Start <= unit) style++;
            if (style != chainStyle)
            {
                chain = Fonts.GetChain(styles[style].Style.Font, styles[style].Style.Language);
                chainStyle = style;
                previous = -1;
            }
            var properties = CharacterData.Get(Utf16.CodePointAt(text, g, out _));
            ItemKind kind;
            int face;
            if (properties.LineBreakClass is LineBreakClass.BK or LineBreakClass.CR or LineBreakClass.LF or LineBreakClass.NL ||
                properties.BidiClass == BidiClass.B)
            {
                kind = ItemKind.Break;
                face = Math.Max(previous, 0);
            }
            else if (text[g] == '\t')
            {
                kind = ItemKind.Tab;
                face = Math.Max(previous, 0);
            }
            else if (text[g] == '\uFFFC' && ObjectAt(unit) is >= 0 and var at)
            {
                // An item of its own: a unit with the object's index for a face.
                kind = ItemKind.Object;
                face = at;
            }
            else
            {
                kind = ItemKind.Text;
                face = previous = chain!.Find(text[g..end], previous);
            }
            for (var u = g; u < end; u++)
            {
                context.UnitKinds[u] = kind;
                context.UnitFaces[u] = face;
                context.UnitStyles[u] = style;
            }
            g = end;
        }

        Span<ScriptRuns.OpenBracket> brackets = stackalloc ScriptRuns.OpenBracket[ScriptRuns.BracketStackSize];
        var scripts = new ScriptRuns(text, brackets);
        while (scripts.MoveNext(out var runStart, out var runEnd, out var script))
        {
            for (var i = runStart; i < runEnd;)
            {
                var j = i + 1;
                var level = _levels[paragraph.Start + i];
                while (j < runEnd && _levels[paragraph.Start + j] == level && context.UnitKinds[j] == context.UnitKinds[i] &&
                    context.UnitKinds[j] != ItemKind.Break && context.UnitFaces[j] == context.UnitFaces[i] &&
                    context.UnitStyles[j] == context.UnitStyles[i])
                {
                    j++;
                }
                var itemStyle = styles[context.UnitStyles[i]].Style;
                var isObject = context.UnitKinds[i] == ItemKind.Object;
                var typeface = !isObject && context.UnitFaces[i] >= 0 && Fonts.GetChain(itemStyle.Font, itemStyle.Language).TryGet(context.UnitFaces[i], out var entry)
                    ? Fonts.GetTypeface(entry, itemStyle.Font, itemStyle.Size)
                    : null;
                Grow(ref _items, _itemCount + 1);
                var styleRun = styles[context.UnitStyles[i]];
                _items[_itemCount] = new Item(paragraph.Start + i, paragraph.Start + j, script, level, itemStyle, typeface,
                    context.UnitKinds[i], TabInterval(typeface, itemStyle.Size), 0, 0, styleRun.Paint, styleRun.Decoration, styleRun.BaselineShift,
                    isObject ? context.UnitFaces[i] : -1);
                _unitItems.AsSpan(paragraph.Start + i, j - i).Fill(_itemCount);
                _itemCount++;
                i = j;
            }
        }
    }

    /// <summary>The index of the object at <paramref name="offset"/>; -1 if none is.</summary>
    private int ObjectAt(int offset)
    {
        var low = 0;
        var high = _objectCount - 1;
        while (low <= high)
        {
            var middle = (low + high) >>> 1;
            var at = _objects[middle].Offset;
            if (at == offset) return middle;
            if (at < offset) low = middle + 1;
            else high = middle - 1;
        }
        return -1;
    }

    /// <summary>The index of the style the text at <paramref name="offset"/> is in.</summary>
    private int StyleAt(int offset)
    {
        var low = 0;
        var high = _styleCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_styles[middle].Start <= offset) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>Eight spaces of the typeface; 0 without one.</summary>
    private static float TabInterval(Typeface? typeface, float size) =>
        typeface is not null && typeface.Face.TryGetGlyph(' ', out var space) ? 8 * typeface.GetAdvanceWidth(space) * size / typeface.UnitsPerEm : 0;

    /// <summary>Shapes an item, keeping its glyphs, and each cluster's advance and whether breaking before it is safe.</summary>
    private void ShapeItem(LayoutContext context, int index)
    {
        ref var item = ref _items[index];
        item.GlyphStart = _shapedCount;
        if (item.Kind != ItemKind.Text || item.Typeface is null)
        {
            // Nothing shaped: each unit stands alone, an object as wide as it is.
            _flags.AsSpan(item.Start, item.End - item.Start).Fill(ClusterStart);
            if (item.Kind == ItemKind.Object) _advances[item.Start] = _objects[item.Object].Width;
            return;
        }
        var paragraph = ParagraphOf(item.Start);
        var shaper = Run(context, paragraph, item, item.Start, item.End, (item.Level & 1) == 1);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        Grow(ref _shapedGlyphs, _shapedCount + glyphs.Length);
        for (var i = 0; i < glyphs.Length; i++)
        {
            var cluster = paragraph.Start + glyphs[i].Cluster;
            var advance = positions[i].XAdvance * scale;
            _shapedGlyphs[_shapedCount++] = new ShapedGlyph((ushort)glyphs[i].Codepoint, cluster, advance,
                positions[i].XOffset * scale, -positions[i].YOffset * scale);
            _advances[cluster] += advance;
            _flags[cluster] |= ClusterStart;
            if ((glyphs[i].Mask & GlyphFlags.UnsafeToBreak) != 0) _flags[cluster] |= UnsafeToBreak;
        }
        item.GlyphCount = _shapedCount - item.GlyphStart;
    }

    /// <summary>Shapes <paramref name="start"/> to <paramref name="end"/> of an item, with the rest of its paragraph as context.</summary>
    private TextShaper Run(LayoutContext context, in Paragraph paragraph, in Item item, int start, int end, bool rightToLeft)
    {
        // The shaper sees the paragraph around the text as context, but none past where a line cut short stops.
        var text = _text.Span.Slice(paragraph.Start, Math.Min(paragraph.End, _shownEnd) - paragraph.Start);
        var shaper = context.Shaper;
        ShapedUnits += end - start;
        shaper.Shape(item.Typeface!, text, start - paragraph.Start, end - start, item.Script,
            rightToLeft ? TextDirection.RightToLeft : TextDirection.LeftToRight, item.Style.OpenTypeLanguage, item.Style.FeatureSettings,
            beginningOfText: start == paragraph.Start, endOfText: end == paragraph.ContentEnd, pointSize: item.Style.Size,
            languageTag: item.Style.LanguageTag);
        return shaper;
    }

    private ref readonly Paragraph ParagraphOf(int offset)
    {
        var low = 0;
        var high = _paragraphCount - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_paragraphs[middle].Start <= offset) low = middle;
            else high = middle - 1;
        }
        return ref _paragraphs[low];
    }

    /// <summary>Whether a line may end before <paramref name="offset"/> without shaping the text on either side again.</summary>
    private bool IsSafe(int offset) =>
        offset <= 0 || offset >= _text.Length || _unitItems[offset] != _unitItems[offset - 1] ||
        (_flags[offset] & (ClusterStart | UnsafeToBreak)) == ClusterStart;

    // ---- Breaking lines ----

    private void BreakLines()
    {
        var context = Context;
        var n = _text.Length;
        TextBuffers.Fit(ref _work, n);
        _advances.AsSpan(0, n).CopyTo(_work);
        KeepDrawnRuns();
        _lineCount = 0;
        _runCount = 0;
        _glyphCount = 0;
        // The lines, runs and glyphs of a much longer text are given up (see TextBuffers) only now: the runs drawn before
        // were just read for reuse, and their counts start over.
        TextBuffers.Trim(ref _lines, n);
        TextBuffers.Trim(ref _runs, n);
        TextBuffers.Trim(ref _glyphs, n);
        TextBuffers.Trim(ref _glyphAdvances, n);
        TextBuffers.Trim(ref _glyphClusters, n);
        _width = 0;
        _truncated = false;
        var top = 0f;
        for (var p = 0; p < _paragraphCount && !_truncated; p++)
        {
            var paragraph = _paragraphs[p];
            // Text that ends with a line separator (or a vertical tab or form feed) has an empty line after it, as one
            // with no text has a line: they hold the paragraph separator, if there is one.
            var emptyLast = paragraph.ContentEnd == paragraph.Start || _items[_unitItems[paragraph.ContentEnd - 1]].Kind == ItemKind.Break;
            var paragraphsAfter = p < _paragraphCount - 1;
            _hyphenatedInRow = 0;
            for (var start = paragraph.Start; start < paragraph.ContentEnd;)
            {
                _lineLimit = Math.Max(0, _maxWidth - IndentOf(start, paragraph));
                var end = FindLineEnd(context, paragraph, start);
                _hyphenatedInRow = _lineHyphenated ? _hyphenatedInRow + 1 : 0;
                if (IsLastLineAllowed && (end < paragraph.ContentEnd || emptyLast || paragraphsAfter))
                {
                    Truncate(context, paragraph, start, ref top);
                    break;
                }
                AddLine(context, paragraph, start, end, end == paragraph.ContentEnd && !emptyLast ? paragraph.End : end, ref top);
                start = end;
            }
            if (emptyLast && !_truncated)
            {
                _lineHyphenated = false;
                if (IsLastLineAllowed && paragraphsAfter)
                {
                    _lineLimit = Math.Max(0, _maxWidth - IndentOf(paragraph.ContentEnd, paragraph));
                    Truncate(context, paragraph, paragraph.ContentEnd, ref top);
                }
                else
                {
                    AddLine(context, paragraph, paragraph.ContentEnd, paragraph.ContentEnd, paragraph.End, ref top);
                }
            }
        }
        _height = top;
        Align();
        PlaceObjects();
        Grow(ref _glyphRuns, _runCount);
        _glyphRuns.AsSpan(0, _runCount).Clear();
    }

    /// <summary>Whether the line about to be added is the last <see cref="MaxLines"/> allows.</summary>
    private bool IsLastLineAllowed => _maxLines > 0 && _lineCount == _maxLines - 1;

    /// <summary>
    /// Adds the line from <paramref name="start"/> as the last one allowed, the text going on after it: as much of the
    /// text from <paramref name="start"/> as fits with an ellipsis after it, cut between grapheme clusters and without
    /// the spaces before the cut, then the ellipsis.
    /// </summary>
    /// <remarks>
    /// The cut is found from the advances of the text's shaping; the end of the text before a cut, from the last place
    /// breaking is safe, is shaped again with nothing after it, or with the ellipsis where that is in the same font and
    /// direction (so a pair kerned against it, as "r…", is), which may make it wider or narrower than the advances say
    /// (see <see cref="Fits"/>): the cut moves back while it doesn't fit, then on while the next does.
    /// </remarks>
    private void Truncate(LayoutContext context, in Paragraph paragraph, int start, ref float top)
    {
        _truncated = true;
        _lineHyphenated = false;
        var contentEnd = paragraph.ContentEnd;
        // The working advances: the text's shaping (finding where the line would have ended may have shaped its end on
        // its own), with the line's start shaped from there where breaking there isn't safe, as a line's start is.
        _advances.AsSpan(start, contentEnd - start).CopyTo(_work.AsSpan(start));
        if (start < contentEnd && !IsSafe(start)) Reshape(context, start, Math.Min(_items[_unitItems[start]].End, contentEnd));

        // The longest text that fits by those advances, with the ellipsis in the style of its last character.
        var text = _text.Span.Slice(0, contentEnd);
        var cut = start;
        var x = 0f;
        var visible = 0f;
        var lastVisible = -1;
        var unit = start;
        var ellipsis = EllipsisBefore(start, start, paragraph);
        for (var boundary = start; boundary < contentEnd;)
        {
            var next = Graphemes.NextBoundary(text, boundary);
            for (; unit < next; unit++)
            {
                x += Advance(unit, x);
                if (IsHanging(unit)) continue;
                visible = x;
                if (lastVisible < 0 || _unitItems[unit] != _unitItems[lastVisible]) ellipsis = EllipsisIn(unit);
                lastVisible = unit;
            }
            if (visible + ellipsis.Width > _lineLimit + Tolerance) break;
            cut = next;
            boundary = next;
        }
        cut = TrimHanging(start, cut);
        while (!Fits(context, paragraph, start, cut)) cut = TrimHanging(start, PreviousGrapheme(start, cut));
        for (var boundary = cut; boundary < contentEnd;)
        {
            boundary = Graphemes.NextBoundary(text, boundary);
            var next = TrimHanging(start, boundary);
            if (next <= cut) continue;
            if (!Fits(context, paragraph, start, next)) break;
            cut = next;
        }

        ellipsis = EllipsisBefore(cut, start, paragraph);
        if (cut > start && ShapedWithEnd(ellipsis, paragraph)) ellipsis = ellipsis with { Joined = true };
        _shownEnd = cut;
        try
        {
            AddLine(context, paragraph, start, cut, cut, ref top, ellipsis);
        }
        finally
        {
            _shownEnd = int.MaxValue;
        }
    }

    /// <summary>
    /// Whether the text from <paramref name="start"/> to <paramref name="cut"/> fits on the line with the ellipsis after
    /// it: up to the last place before the cut where breaking is safe, by the working advances; from there, shaped
    /// again with nothing after it, or with the ellipsis (see <see cref="ShapedWithEnd"/>); by the working advances
    /// alone where the cut itself is safe and the ellipsis is shaped apart. Nothing before the ellipsis always fits,
    /// too wide as the ellipsis may be.
    /// </summary>
    private bool Fits(LayoutContext context, in Paragraph paragraph, int start, int cut)
    {
        if (cut <= start) return true;
        var ellipsis = EllipsisBefore(cut, start, paragraph);
        var joined = ShapedWithEnd(ellipsis, paragraph);
        if (!joined && IsSafe(cut)) return Measure(start, cut) + ellipsis.Width <= _lineLimit + Tolerance;
        ref readonly var item = ref _items[_unitItems[cut - 1]];
        if (item.Kind != ItemKind.Text || item.Typeface is null) return Measure(start, cut) + ellipsis.Width <= _lineLimit + Tolerance;
        // From the last place breaking is safe: what comes before it is shaped as the text is, whatever follows.
        var from = cut - 1;
        var earliest = Math.Max(item.Start, start);
        while (from > earliest && !IsSafe(from)) from--;
        var x = 0f;
        for (var u = start; u < from; u++) x += Advance(u, x);
        var shaper = ShapeEnd(context, paragraph, item, from, cut, joined);
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        foreach (var position in shaper.Positions) x += position.XAdvance * scale;
        return x + (joined ? 0 : ellipsis.Width) <= _lineLimit + Tolerance;
    }

    /// <summary>
    /// Whether the ellipsis is shaped with the text before it: in the same font, at the same level, as the text it follows
    /// would be shaped with it (laid out as text, it would be in that text's item).
    /// </summary>
    private bool ShapedWithEnd(in Ellipsis ellipsis, in Paragraph paragraph) =>
        ellipsis.Count == 1 && ellipsis.Item >= 0 && _items[ellipsis.Item] is { Kind: ItemKind.Text } item &&
        ReferenceEquals(item.Typeface, ellipsis.Typeface) && item.Level == paragraph.Level;

    /// <summary>
    /// Shapes the text of <paramref name="item"/> from <paramref name="from"/> to <paramref name="cut"/>, the end of a line
    /// cut short, with the text before it as context and nothing after it but, if <paramref name="withEllipsis"/>, the
    /// ellipsis, shaped with it (its glyphs' clusters are <paramref name="cut"/>). Clusters are offsets in the text.
    /// </summary>
    private TextShaper ShapeEnd(LayoutContext context, in Paragraph paragraph, in Item item, int from, int cut, bool withEllipsis)
    {
        // A few characters before are all the context shaping looks at (HarfBuzz keeps five), whole code points.
        var contextStart = Math.Max(paragraph.Start, from - EndContext);
        if (contextStart > paragraph.Start && char.IsLowSurrogate(_text.Span[contextStart])) contextStart--;
        var length = cut - contextStart + (withEllipsis ? 1 : 0);
        Grow(ref _endText, length);
        _text.Span[contextStart..cut].CopyTo(_endText);
        if (withEllipsis) _endText[cut - contextStart] = EllipsisCharacter;
        var shaper = context.Shaper;
        ShapedUnits += length - (from - contextStart);
        shaper.Shape(item.Typeface!, _endText.AsSpan(0, length), from - contextStart, length - (from - contextStart), item.Script,
            (item.Level & 1) == 1 ? TextDirection.RightToLeft : TextDirection.LeftToRight, item.Style.OpenTypeLanguage, item.Style.FeatureSettings,
            beginningOfText: from == paragraph.Start, endOfText: false, pointSize: item.Style.Size, languageTag: item.Style.LanguageTag);
        _endTextStart = contextStart;
        return shaper;
    }

    /// <summary>How much of the text before the end of a line cut short its shaping sees.</summary>
    private const int EndContext = 8;

    // Where the text ShapeEnd last shaped starts in the layout's text: its clusters are from there.
    private int _endTextStart;

    /// <summary><paramref name="end"/>, less the spaces, tabs and separators before it, down to <paramref name="start"/>.</summary>
    private int TrimHanging(int start, int end)
    {
        while (end > start && IsHanging(end - 1)) end--;
        return end;
    }

    /// <summary>
    /// The ellipsis after a line from <paramref name="start"/> cut at <paramref name="cut"/>: in the style of the
    /// character before the cut; where the line keeps no text, of the line's first character, or of the separator that
    /// ends the paragraph for an empty line.
    /// </summary>
    private Ellipsis EllipsisBefore(int cut, int start, in Paragraph paragraph)
    {
        if (cut > start) return EllipsisIn(cut - 1);
        if (start < paragraph.End) return EllipsisIn(start);
        return EllipsisIn(start > 0 ? start - 1 : -1);
    }

    /// <summary>
    /// The ellipsis in the style of the text at <paramref name="unit"/> (the first style for -1): in the first font of
    /// its chain where that has one, else in the font of the text where that does (as a common character is set,
    /// see <see cref="FontLibrary.FontChain.Find"/>), else in the first font of the chain with one; three full stops
    /// where none has it.
    /// </summary>
    private Ellipsis EllipsisIn(int unit)
    {
        var item = unit >= 0 ? _unitItems[unit] : -1;
        var style = item >= 0 ? _items[item].Style : _styles[0].Style;
        var chain = Fonts.GetChain(style.Font, style.Language);
        Typeface? typeface = null;
        if (chain.TryGet(0, out var first) && first.Face.TryGetGlyph(EllipsisCharacter, out _))
        {
            typeface = Fonts.GetTypeface(first, style.Font, style.Size);
        }
        else if (item >= 0 && _items[item].Typeface is { } own && own.Face.TryGetGlyph(EllipsisCharacter, out _))
        {
            typeface = own;
        }
        else if (chain.TryGet(chain.Find("\u2026", -1), out var entry))
        {
            typeface = Fonts.GetTypeface(entry, style.Font, style.Size);
        }
        if (typeface is null) return new Ellipsis(null, style.Size, 0, 0, 0, item);
        var count = 1;
        if (!typeface.Face.TryGetGlyph(EllipsisCharacter, out var glyph))
        {
            count = typeface.Face.TryGetGlyph('.', out glyph) ? 3 : 1;
        }
        var advance = typeface.GetAdvanceWidth(glyph) * style.Size / typeface.UnitsPerEm;
        return new Ellipsis(typeface, style.Size, glyph, count, advance, item);
    }

    private const char EllipsisCharacter = '\u2026';

    /// <summary>
    /// The ellipsis a line cut short ends with: <paramref name="Count"/> of <paramref name="Glyph"/> (one ellipsis, or
    /// three full stops) in <paramref name="Typeface"/> (none where no font has either), each <paramref name="Advance"/>
    /// wide, drawn as the text of <paramref name="Item"/> is (its color, decoration and baseline); shaped with the end
    /// of that text where <paramref name="Joined"/> (see <see cref="ShapedWithEnd"/>), so its glyph is the last of the
    /// line's last run rather than a run of its own.
    /// </summary>
    private readonly record struct Ellipsis(Typeface? Typeface, float Size, ushort Glyph, int Count, float Advance, int Item, bool Joined = false)
    {
        public float Width => Count * Advance;
    }

    /// <summary>
    /// Keeps the glyph runs drawn since the lines were last broken, so that runs the new lines have unchanged (all of
    /// them when no line's text changes, as for most widths a resizing window passes through, or when only the
    /// alignment does) draw with them rather than new ones. Lines broken again before being drawn keep those drawn
    /// before.
    /// </summary>
    private void KeepDrawnRuns()
    {
        var drawn = 0;
        for (var r = 0; r < _runCount; r++)
        {
            if (_glyphRuns[r] is not null) drawn++;
        }
        if (drawn == 0) return;
        Grow(ref _drawnStarts, drawn);
        Grow(ref _drawnRuns, drawn);
        _drawnRuns.AsSpan(drawn).Clear();
        _drawnCount = 0;
        for (var r = 0; r < _runCount; r++)
        {
            if (_glyphRuns[r] is not { } glyphRun) continue;
            // Runs that draw glyphs hold text, and runs don't overlap, so their starts differ.
            _drawnStarts[_drawnCount] = _runs[r].Start;
            _drawnRuns[_drawnCount++] = glyphRun;
        }
        _drawnStarts.AsSpan(0, _drawnCount).Sort(_drawnRuns.AsSpan(0, _drawnCount));
    }

    /// <summary>Takes the glyph run drawn before for the text <paramref name="run"/> holds, if its glyphs are the same.</summary>
    private GlyphRun? TakeDrawnRun(in TextLayoutRun run)
    {
        var i = _drawnStarts.AsSpan(0, _drawnCount).BinarySearch(run.Start);
        if (i < 0 || _drawnRuns[i] is not { } drawn) return null;
        if (!ReferenceEquals(drawn.Typeface, run.Typeface) || drawn.FontSize != run.FontSize ||
            !drawn.Glyphs.SequenceEqual(_glyphs.AsSpan(run.GlyphStart, run.GlyphCount)))
        {
            return null;
        }
        _drawnRuns[i] = null;
        return drawn;
    }

    /// <summary>
    /// Where the line from <paramref name="start"/> ends: at the last break opportunity it fits up to (or a mandatory
    /// one), or, where even the first doesn't fit, after the last grapheme cluster that does (at least one), or with
    /// <see cref="BreakWithinWords"/> off at that first opportunity.
    /// </summary>
    private int FindLineEnd(LayoutContext context, in Paragraph paragraph, int start)
    {
        // A line starting where breaking isn't safe starts with its item's text shaped again from there: in chunks that
        // double, as far as the line reaches, so that a long run with nowhere safe to break costs its lines' lengths.
        var headLimit = IsSafe(start) ? start : _items[_unitItems[start]].End;
        var headEnd = start;

        var limit = paragraph.ContentEnd;
        var end = -1;
        // Where the line ends inside a word, if it does: the hyphen drawn there is part of its width.
        var hyphenAt = -1;
        var x = 0f;
        var visible = 0f;
        // Whether the line's first word runs past the width, kept whole (BreakWithinWords off): it ends at the first
        // opportunity after.
        var overflowing = false;
        for (var e = start + 1; e <= limit; e++)
        {
            if (e - 1 >= headEnd && headEnd < headLimit)
            {
                headEnd = Math.Min(headLimit, start + Math.Max(HeadChunk, 2 * (headEnd - start)));
                Reshape(context, start, headEnd);
            }
            x += Advance(e - 1, x);
            if (!IsHanging(e - 1)) visible = x;
            // Advances aren't negative: once past the width, no opportunity further on fits.
            if (!overflowing && visible > _lineLimit + Tolerance)
            {
                // The word that doesn't fit, broken with a hyphen where it may be and that fits. A word that fits on no
                // line is broken so even after two hyphens in a row: at a place its language allows, not anywhere.
                if (_hyphenation && (_hyphenatedInRow < MaxHyphenatedInRow || end < 0) && Hyphenate(paragraph, start, end < 0 ? start : end, e, x) is > 0 and var at)
                {
                    end = hyphenAt = at;
                }
                else if (end < 0 && _breakWithinWords)
                {
                    end = BreakWithinWord(start, limit);
                    // Spaces after where the word was cut hang at the end of its line, as they do after a word.
                    while (end < limit && IsHanging(end) && _items[_unitItems[end]].Kind != ItemKind.Break) end++;
                }
                else if (end < 0)
                {
                    // Kept whole: the line ends at the first opportunity from here on, this unit's end included (the
                    // text's end, or right after a hyphen).
                    overflowing = true;
                }
                if (!overflowing) break;
            }
            if (e < limit && _breaks[e] == LineBreakOpportunity.None) continue;
            // After a soft hyphen, the line ends with the hyphen it shows, which has to fit too (unless the word already
            // runs past the width); one that starts the line (cut before as a word that fits nowhere was) breaks nothing,
            // and would be a line with only the hyphen.
            if (e < limit && IsSoftHyphen(e - 1) && (e - 1 == start || (!overflowing && visible + HyphenAdvance(e - 1) > _lineLimit + Tolerance))) continue;
            end = e;
            if (overflowing || (e < limit && _breaks[e] == LineBreakOpportunity.Mandatory)) break;
        }

        // Where breaking at the end isn't safe, the line's last item is shaped again up to it, which may make it too
        // wide: then it ends at the opportunity before, or, with none (as in a word broken alone), the grapheme cluster
        // before, down to the first.
        while (!IsSafe(end))
        {
            var fragment = Math.Max(_items[_unitItems[end - 1]].Start, start);
            Reshape(context, fragment, end);
            if (Measure(start, end) + (end == hyphenAt || IsSoftHyphenEnd(end, limit) ? HyphenAdvance(end - 1) : 0) <= _lineLimit + Tolerance) break;
            var earlier = PreviousOpportunity(start, end);
            if (earlier <= start)
            {
                // A word kept whole stays whole, too wide as it is.
                if (!_breakWithinWords) break;
                earlier = PreviousGrapheme(start, end);
                if (earlier <= start) break;
            }
            // The next line starts at the new end, with the item's advances (shaped again first if it starts where
            // breaking isn't safe). Those before it are shaped again, from the line's start, unless it is safe.
            _advances.AsSpan(fragment, end - fragment).CopyTo(_work.AsSpan(fragment));
            end = earlier;
        }
        // The text after the line has its item's advances again, for the next line.
        if (headEnd > end) _advances.AsSpan(end, headEnd - end).CopyTo(_work.AsSpan(end));
        _lineHyphenated = end == hyphenAt || IsSoftHyphenEnd(end, limit);
        return end;
    }

    /// <summary>
    /// The most lines in a row hyphenation ends inside a word, as typesetters keep to; but for words too long for a line
    /// alone, which break where they may rather than anywhere.
    /// </summary>
    private const int MaxHyphenatedInRow = 2;

    /// <summary>
    /// Where the line from <paramref name="start"/> may end inside the word that overflows it at unit
    /// <paramref name="overflow"/> - 1 (its width <paramref name="width"/> up to <paramref name="overflow"/>), with a hyphen
    /// that fits: the last place the word's language lets it break, after the line's start; or -1. The word runs from
    /// the break opportunity at or before <paramref name="from"/> to the next one after the overflow, less what isn't
    /// letters at its ends (quotes, punctuation, spaces).
    /// </summary>
    private int Hyphenate(in Paragraph paragraph, int start, int from, int overflow, float width)
    {
        var text = _text.Span;
        var wordStart = from;
        while (wordStart > paragraph.Start && _breaks[wordStart] == LineBreakOpportunity.None) wordStart--;
        var wordEnd = overflow;
        while (wordEnd < paragraph.ContentEnd && _breaks[wordEnd] == LineBreakOpportunity.None) wordEnd++;
        while (wordStart < wordEnd && !char.IsLetter(text[wordStart])) wordStart++;
        while (wordEnd > wordStart && !char.IsLetter(text[wordEnd - 1])) wordEnd--;
        if (wordEnd - wordStart > Hyphenator.MaxWordLength || overflow <= wordStart) return -1;
        if (Hyphenator.ForLanguage(_styles[StyleAt(wordStart)].Style.Language) is not { } hyphenator) return -1;
        // Words in capitals are names and abbreviations, not broken.
        var word = text[wordStart..wordEnd];
        if (!word.ContainsAnyExcept(s_uppercaseLetters)) return -1;
        Span<bool> breaks = stackalloc bool[Hyphenator.MaxWordLength];
        hyphenator.Hyphenate(word, breaks);

        // Back from the overflow, taking each unit's advance off the width, to the last place that fits with the hyphen.
        for (var u = overflow - 1; u > start && u > wordStart; u--)
        {
            width -= _items[_unitItems[u]].Kind == ItemKind.Tab ? 0 : _work[u];
            // Between two letters, so a grapheme boundary; where it isn't safe to break (in a ligature), the line's end is
            // shaped again and measured once more, as for any break (see FindLineEnd).
            if (u >= wordEnd || !breaks[u - wordStart]) continue;
            if (width + HyphenAdvance(u - 1) <= _lineLimit + Tolerance) return u;
        }
        return -1;
    }

    // Every uppercase ASCII letter, for telling a word in capitals.
    private static readonly System.Buffers.SearchValues<char> s_uppercaseLetters = System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ");

    private bool IsSoftHyphen(int unit) => _text.Span[unit] == '\u00AD';

    /// <summary>Whether the line ending at <paramref name="end"/> breaks after a soft hyphen (not the paragraph's last).</summary>
    private bool IsSoftHyphenEnd(int end, int limit) => end > 0 && end < limit && IsSoftHyphen(end - 1);

    /// <summary>
    /// The hyphen drawn after unit <paramref name="unit"/> where a line breaks there, in its font: U+2010 HYPHEN if the face
    /// has it, else the hyphen-minus; null for text with no font, or one with neither.
    /// </summary>
    private (ushort Glyph, float Advance)? HyphenAfter(int unit)
    {
        ref readonly var item = ref _items[_unitItems[unit]];
        if (item.Kind != ItemKind.Text || item.Typeface is not { } typeface) return null;
        if (!typeface.Face.TryGetGlyph(0x2010, out var glyph) && !typeface.Face.TryGetGlyph('-', out glyph)) return null;
        return (glyph, typeface.GetAdvanceWidth(glyph) * item.Style.Size / typeface.UnitsPerEm);
    }

    private float HyphenAdvance(int unit) => HyphenAfter(unit)?.Advance ?? 0;

    /// <summary>The last break opportunity after <paramref name="start"/> and before <paramref name="end"/>; <paramref name="start"/> if none.</summary>
    private int PreviousOpportunity(int start, int end)
    {
        var earlier = end - 1;
        while (earlier > start && _breaks[earlier] == LineBreakOpportunity.None) earlier--;
        return earlier;
    }

    /// <summary>The last grapheme cluster boundary after <paramref name="start"/> and before <paramref name="end"/>; <paramref name="start"/> if none.</summary>
    private int PreviousGrapheme(int start, int end)
    {
        var text = _text.Span.Slice(0, end);
        var earlier = start;
        for (var b = Graphemes.NextBoundary(text, start); b < end; b = Graphemes.NextBoundary(text, b)) earlier = b;
        return earlier;
    }

    /// <summary>
    /// The end of the last grapheme cluster from <paramref name="start"/> that fits (at least the first), up to
    /// <paramref name="limit"/>, the end of the paragraph's text.
    /// </summary>
    private int BreakWithinWord(int start, int limit)
    {
        var text = _text.Span.Slice(0, limit);
        var end = -1;
        var x = 0f;
        var visible = 0f;
        var unit = start;
        for (var boundary = start; boundary < limit;)
        {
            var next = Graphemes.NextBoundary(text, boundary);
            for (; unit < next; unit++)
            {
                x += Advance(unit, x);
                if (!IsHanging(unit)) visible = x;
            }
            if (end >= 0 && visible > _lineLimit + Tolerance) break;
            // After a soft hyphen, the line would end with the hyphen it shows; where that doesn't fit, the text is cut
            // elsewhere (the soft hyphen, cut before, starts the next line and shows nothing).
            if (end < 0 || next == limit || !IsSoftHyphen(next - 1) || visible + HyphenAdvance(next - 1) <= _lineLimit + Tolerance) end = next;
            boundary = next;
        }
        return end;
    }

    /// <summary>The width of the text from <paramref name="start"/> to <paramref name="end"/>, without spaces at its end.</summary>
    private float Measure(int start, int end)
    {
        var x = 0f;
        var visible = 0f;
        for (var u = start; u < end; u++)
        {
            x += Advance(u, x);
            if (!IsHanging(u)) visible = x;
        }
        return visible;
    }

    /// <summary>The advance of the cluster starting at <paramref name="unit"/> (0 inside a cluster), a tab's from <paramref name="x"/>.</summary>
    private float Advance(int unit, float x)
    {
        MeasuredUnits++;
        return _items[_unitItems[unit]].Kind == ItemKind.Tab ? TabAdvance(_items[_unitItems[unit]].TabInterval, x) : _work[unit];
    }

    /// <summary>To the next tab stop after <paramref name="x"/>, or the one after it if that is less than half a space away.</summary>
    internal static float TabAdvance(float interval, float x)
    {
        if (!(interval > 0)) return 0;
        var advance = (MathF.Floor(x / interval) + 1) * interval - x;
        return advance < interval / 16 ? advance + interval : advance;
    }

    /// <summary>The advance of a run of tabs from <paramref name="x"/>.</summary>
    private float TabsAdvance(in LogicalRun run, float x)
    {
        var interval = _items[run.Item].TabInterval;
        var width = 0f;
        for (var u = run.Start; u < run.End; u++) width += TabAdvance(interval, x + width);
        return width;
    }

    /// <summary>Whether a unit hangs at the end of a line: whitespace, a tab, or a separator.</summary>
    private bool IsHanging(int unit) =>
        _classes[unit] is BidiClass.WS or BidiClass.S or BidiClass.B || _items[_unitItems[unit]].Kind == ItemKind.Break;

    /// <summary>Shapes part of an item again, writing its clusters' advances over the item's in the line's working copy.</summary>
    private void Reshape(LayoutContext context, int start, int end)
    {
        ref readonly var item = ref _items[_unitItems[start]];
        if (item.Kind != ItemKind.Text || item.Typeface is null)
        {
            _advances.AsSpan(start, end - start).CopyTo(_work.AsSpan(start));
            return;
        }
        _work.AsSpan(start, end - start).Clear();
        var paragraph = ParagraphOf(start);
        var shaper = Run(context, paragraph, item, start, end, (item.Level & 1) == 1);
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        for (var i = 0; i < glyphs.Length; i++) _work[paragraph.Start + glyphs[i].Cluster] += positions[i].XAdvance * scale;
    }

    /// <summary>
    /// Adds the line from <paramref name="start"/> to <paramref name="end"/>, with the separator after it up to
    /// <paramref name="textEnd"/>: its runs in display order (rule L2, with L1's levels), their glyphs, and its metrics;
    /// for a line cut short, with <paramref name="ellipsis"/> after its text, a run of its own at the paragraph's level.
    /// </summary>
    private void AddLine(LayoutContext context, in Paragraph paragraph, int start, int end, int textEnd, ref float top, in Ellipsis ellipsis = default)
    {
        var length = textEnd - start;
        // A run for each unit at most, and the ellipsis.
        context.GrowLine(length + 1);
        var levels = context.LineLevels.AsSpan(0, length);
        if (length > 0)
        {
            var range = paragraph.End - paragraph.Start;
            BidiParagraph.GetLineLevels(_classes.AsSpan(paragraph.Start, range), _trail.AsSpan(paragraph.Start, range),
                _levels.AsSpan(paragraph.Start, range), paragraph.Level, start - paragraph.Start, textEnd - paragraph.Start, levels);
        }

        // Runs in logical order: where the item or the line's level changes, leaving out separators.
        var runCount = 0;
        for (var u = start; u < end;)
        {
            var item = _unitItems[u];
            var level = levels[u - start];
            var v = u + 1;
            while (v < end && _unitItems[v] == item && levels[v - start] == level) v++;
            if (_items[item].Kind != ItemKind.Break) context.LogicalRuns[runCount++] = new LogicalRun(u, v, item, level, 0, 0);
            u = v;
        }
        // The ellipsis, after the text: a neutral at the line's end, so at the paragraph's level.
        if (ellipsis.Count > 0 && !ellipsis.Joined) context.LogicalRuns[runCount++] = new LogicalRun(end, end, -1, paragraph.Level, 0, 0);

        // Glyphs and widths in logical order, so that tabs know how far along the line they start.
        var x = 0f;
        for (var r = 0; r < runCount; r++)
        {
            ref var run = ref context.LogicalRuns[r];
            run.GlyphStart = _glyphCount;
            run.Width = run.Item < 0 ? AddEllipsis(ellipsis, end)
                : ellipsis.Joined && r == runCount - 1 ? AddGlyphsWithEllipsis(context, paragraph, run)
                : _items[run.Item].Kind switch
                {
                    ItemKind.Tab => TabsAdvance(run, x),
                    ItemKind.Object => _objects[_items[run.Item].Object].Width,
                    _ => AddGlyphs(context, run),
                };
            // A line that ends inside a word ends with a hyphen, the last run's last glyph (its first, right to left).
            if (r == runCount - 1 && _lineHyphenated && end == run.End && HyphenAfter(end - 1) is var (hyphen, advance))
            {
                AddHyphen(run, hyphen, advance);
                run.Width += advance;
            }
            x += run.Width;
        }

        // Spaces at the end hang: past the text's end, on the side the paragraph runs to.
        var hangStart = end;
        while (hangStart > start && IsHanging(hangStart - 1)) hangStart--;
        var hang = 0f;
        for (var r = 0; r < runCount; r++)
        {
            ref readonly var run = ref context.LogicalRuns[r];
            if (run.End <= hangStart) continue;
            // A run inside the whitespace hangs whole (a run of tabs is only ever inside it); one that starts before it,
            // text then spaces, hangs the spaces' glyphs.
            if (run.Start >= hangStart)
            {
                hang += run.Width;
                continue;
            }
            for (var g = run.GlyphStart; g < run.GlyphStart + GlyphCountOf(r, runCount, context); g++)
            {
                if (_glyphClusters[g] >= hangStart) hang += _glyphAdvances[g];
            }
        }

        // Display order.
        for (var r = 0; r < runCount; r++) context.RunLevels[r] = context.LogicalRuns[r].Level;
        BidiParagraph.Reorder(context.RunLevels.AsSpan(0, runCount), context.Order);
        Grow(ref _runs, _runCount + runCount);
        var runStart = _runCount;
        var position = (paragraph.Level & 1) == 1 ? -hang : 0f;
        float ascent = 0, descent = 0, gap = 0;
        float objectAscent = 0, objectDescent = 0;
        var any = false;
        for (var k = 0; k < runCount; k++)
        {
            ref readonly var run = ref context.LogicalRuns[context.Order[k]];
            if (run.Item < 0)
            {
                // The ellipsis, drawn as the text before it is.
                var source = ellipsis.Item >= 0 ? _items[ellipsis.Item] : default;
                _runs[_runCount++] = new TextLayoutRun(ellipsis.Typeface, ellipsis.Size, run.GlyphStart, GlyphCountOf(context.Order[k], runCount, context),
                    position, run.Width, run.Start, run.End, run.Level, source.Paint, source.Decoration, source.BaselineShift);
                position += run.Width;
                Extend(ellipsis.Typeface!, ellipsis.Size, source.BaselineShift, ref ascent, ref descent, ref gap, ref any);
                continue;
            }
            var item = _items[run.Item];
            var typeface = item.Kind == ItemKind.Tab ? null : item.Typeface;
            _runs[_runCount++] = new TextLayoutRun(typeface, item.Style.Size, run.GlyphStart,
                GlyphCountOf(context.Order[k], runCount, context), position, run.Width, run.Start, run.End, run.Level, item.Paint, item.Decoration, item.BaselineShift);
            position += run.Width;
            if (item.Kind == ItemKind.Object)
            {
                var o = _objects[item.Object];
                objectAscent = Math.Max(objectAscent, o.Height - o.Descent + item.BaselineShift);
                objectDescent = Math.Max(objectDescent, o.Descent - item.BaselineShift);
            }
            else if (item.Typeface is not null)
            {
                Extend(item.Typeface, item.Style.Size, item.BaselineShift, ref ascent, ref descent, ref gap, ref any);
            }
        }
        // A line with no font of its own (empty, or only a separator or tabs) takes the metrics of its style's first face.
        if (!any)
        {
            var style = _styles[StyleAt(Math.Min(start, Math.Max(_text.Length - 1, 0)))].Style;
            if (Fonts.GetChain(style.Font, style.Language).TryGet(0, out var first))
            {
                Extend(Fonts.GetTypeface(first, style.Font, style.Size), style.Size, 0, ref ascent, ref descent, ref gap, ref any);
            }
        }

        // Objects make the line tall enough for them, standing on its baseline.
        ascent = Math.Max(ascent, objectAscent);
        descent = Math.Max(descent, objectDescent);
        // With a line height set, the gap is in the ascent and descent (see Extend).
        var height = Math.Max(ascent + descent + gap, 0);
        var width = x - hang;
        Grow(ref _lines, _lineCount + 1);
        // Left holds the text's start from the line's runs until Align places the line.
        _lines[_lineCount++] = new TextLine(start, textEnd, top, top + gap / 2 + ascent, height, 0, width, runStart, runCount, paragraph.Level);
        top += height;
        _width = Math.Max(_width, width + IndentOf(start, paragraph));
    }

    /// <summary>The indent of the line starting at <paramref name="start"/>: the first line's, if it starts the paragraph.</summary>
    private float IndentOf(int start, in Paragraph paragraph) => start == paragraph.Start ? _firstLineIndent : 0;

    private int GlyphCountOf(int logical, int runCount, LayoutContext context) =>
        (logical + 1 < runCount ? context.LogicalRuns[logical + 1].GlyphStart : _glyphCount) - context.LogicalRuns[logical].GlyphStart;

    /// <summary>
    /// Makes a line's metrics take in a run's: its font's ascent, descent and line gap, or with a line height set,
    /// its ascent and descent with half the room left in its height above and half below (and no gap), as CSS sets an
    /// inline box; raised by its baseline shift. The first run sets them; later ones only make them larger.
    /// </summary>
    private void Extend(Typeface typeface, float size, float shift, ref float ascent, ref float descent, ref float gap, ref bool any)
    {
        var metrics = typeface.Metrics;
        var scale = size / metrics.UnitsPerEm;
        float runAscent = metrics.Ascent * scale, runDescent = metrics.Descent * scale, runGap = metrics.LineGap * scale;
        if (_lineHeight > 0)
        {
            var leading = (size * _lineHeight) - (runAscent + runDescent);
            runAscent += leading / 2;
            runDescent += leading / 2;
            runGap = 0;
        }
        runAscent += shift;
        runDescent -= shift;
        ascent = any ? Math.Max(ascent, runAscent) : runAscent;
        descent = any ? Math.Max(descent, runDescent) : runDescent;
        gap = any ? Math.Max(gap, runGap) : runGap;
        any = true;
    }

    /// <summary>
    /// Adds a run's glyphs, placed from its origin: cut from its item's where the run starts and ends where breaking is
    /// safe and runs the item's way, else shaped again. Returns the run's advance.
    /// </summary>
    private float AddGlyphs(LayoutContext context, in LogicalRun run)
    {
        ref readonly var item = ref _items[run.Item];
        if (item.Typeface is null) return 0;
        var rightToLeft = (run.Level & 1) == 1;
        var pen = 0f;
        if (!ReshapeEveryRun && rightToLeft == ((item.Level & 1) == 1) &&
            (run.Start == item.Start || IsSafe(run.Start)) && (run.End == item.End || IsSafe(run.End)))
        {
            // The shaper's clusters are monotone, rising left to right and falling right to left, so the run's glyphs
            // are one block of the item's: found by binary search, not by scanning the item, which a paragraph of one
            // item and many lines would otherwise do once a line.
            int lo = item.GlyphStart, hi = item.GlyphStart + item.GlyphCount;
            var from = rightToLeft ? FirstShaped(lo, hi, run.End, true) : FirstShaped(lo, hi, run.Start, false);
            var to = rightToLeft ? FirstShaped(from, hi, run.Start, true) : FirstShaped(from, hi, run.End, false);
            for (var g = from; g < to; g++)
            {
                ref readonly var glyph = ref _shapedGlyphs[g];
                AddGlyph(glyph.Id, pen + glyph.X, glyph.Y, glyph.Advance, glyph.Cluster);
                pen += glyph.Advance;
            }
            return pen;
        }
        var paragraph = ParagraphOf(run.Start);
        var shaper = Run(context, paragraph, item, run.Start, run.End, rightToLeft);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface.UnitsPerEm;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var advance = positions[i].XAdvance * scale;
            AddGlyph((ushort)glyphs[i].Codepoint, pen + positions[i].XOffset * scale, -positions[i].YOffset * scale, advance,
                paragraph.Start + glyphs[i].Cluster);
            pen += advance;
        }
        return pen;
    }

    /// <summary>
    /// The first of the shaped glyphs <paramref name="lo"/> to <paramref name="hi"/> (in the shaper's order) whose
    /// cluster has reached <paramref name="cluster"/>: is at or after it when clusters rise, before it when they fall.
    /// </summary>
    private int FirstShaped(int lo, int hi, int cluster, bool falling)
    {
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            var reached = falling ? _shapedGlyphs[mid].Cluster < cluster : _shapedGlyphs[mid].Cluster >= cluster;
            if (reached) hi = mid;
            else lo = mid + 1;
        }
        return lo;
    }

    /// <summary>
    /// Adds the hyphen <paramref name="glyph"/> at the end of <paramref name="run"/>, the line's last, whose glyphs are the
    /// last added: after them left to right; before them right to left, which moves them along by its advance. It belongs
    /// to the run's last character's cluster.
    /// </summary>
    private void AddHyphen(in LogicalRun run, ushort glyph, float advance)
    {
        if ((run.Level & 1) == 0)
        {
            var pen = 0f;
            for (var g = run.GlyphStart; g < _glyphCount; g++) pen += _glyphAdvances[g];
            AddGlyph(glyph, pen, 0, advance, run.End - 1);
            return;
        }
        AddGlyph(glyph, 0, 0, advance, run.End - 1);
        var last = _glyphCount - 1;
        for (var g = last; g > run.GlyphStart; g--)
        {
            _glyphs[g] = _glyphs[g - 1] with { X = _glyphs[g - 1].X + advance };
            _glyphAdvances[g] = _glyphAdvances[g - 1];
            _glyphClusters[g] = _glyphClusters[g - 1];
        }
        _glyphs[run.GlyphStart] = new GlyphPlacement(glyph, 0, 0);
        _glyphAdvances[run.GlyphStart] = advance;
        _glyphClusters[run.GlyphStart] = run.End - 1;
    }

    /// <summary>
    /// Adds the glyphs of the line's last run, which ends where the line is cut short, shaped with the ellipsis after it
    /// (see <see cref="ShapedWithEnd"/>); returns their width, the ellipsis's with it.
    /// </summary>
    private float AddGlyphsWithEllipsis(LayoutContext context, in Paragraph paragraph, in LogicalRun run)
    {
        ref readonly var item = ref _items[run.Item];
        var shaper = ShapeEnd(context, paragraph, item, run.Start, run.End, withEllipsis: true);
        var glyphs = shaper.Glyphs;
        var positions = shaper.Positions;
        var scale = item.Style.Size / item.Typeface!.UnitsPerEm;
        var pen = 0f;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var advance = positions[i].XAdvance * scale;
            AddGlyph((ushort)glyphs[i].Codepoint, pen + positions[i].XOffset * scale, -positions[i].YOffset * scale, advance, _endTextStart + glyphs[i].Cluster);
            pen += advance;
        }
        return pen;
    }

    /// <summary>Adds the glyphs of <paramref name="ellipsis"/>, belonging to the text cut away from <paramref name="cut"/>; returns their width.</summary>
    private float AddEllipsis(in Ellipsis ellipsis, int cut)
    {
        for (var i = 0; i < ellipsis.Count; i++) AddGlyph(ellipsis.Glyph, i * ellipsis.Advance, 0, ellipsis.Advance, cut);
        return ellipsis.Width;
    }

    private void AddGlyph(ushort id, float x, float y, float advance, int cluster)
    {
        if (_glyphCount == _glyphs.Length)
        {
            var capacity = Math.Max(16, _glyphCount * 2);
            Array.Resize(ref _glyphs, capacity);
            Array.Resize(ref _glyphAdvances, capacity);
            Array.Resize(ref _glyphClusters, capacity);
        }
        _glyphs[_glyphCount] = new GlyphPlacement(id, x, y);
        _glyphAdvances[_glyphCount] = advance;
        _glyphClusters[_glyphCount] = cluster;
        _glyphCount++;
    }

    /// <summary>Notes where each object's run put it, for <see cref="ObjectPlacements"/>.</summary>
    private void PlaceObjects()
    {
        Grow(ref _placements, _objectCount);
        _placementCount = 0;
        if (_objectCount == 0) return;
        for (var l = 0; l < _lineCount; l++)
        {
            var line = _lines[l];
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
            {
                var run = _runs[r];
                ref readonly var item = ref _items[_unitItems[run.Start]];
                if (item.Kind != ItemKind.Object) continue;
                var o = _objects[item.Object];
                var bottom = line.Baseline - run.BaselineShift + o.Descent;
                _placements[item.Object] = new InlineObjectPlacement(item.Object, l, new Rect(run.X, bottom - o.Height, o.Width, o.Height));
                _placementCount++;
            }
        }
    }

    /// <summary>
    /// Places each line between the edges, as the alignment says: inside what the indent leaves of them, for a first
    /// line. Justified lines are widened to fill it first.
    /// </summary>
    private void Align()
    {
        var edge = float.IsFinite(_maxWidth) ? _maxWidth : _width;
        for (var l = 0; l < _lineCount; l++)
        {
            ref var line = ref _lines[l];
            ref readonly var paragraph = ref ParagraphOf(line.Start);
            var indent = IndentOf(line.Start, paragraph);
            // The indent is at the edge the paragraph starts from.
            var boxLeft = line.IsRightToLeft ? 0 : indent;
            var boxRight = line.IsRightToLeft ? edge - indent : edge;
            var alignment = _alignment;
            if (alignment == TextAlignment.Justify)
            {
                // The last line of a paragraph isn't widened, nor one cut short, which ends where the text stops showing.
                var last = line.End == paragraph.End || (line.End > line.Start && _items[_unitItems[line.End - 1]].Kind == ItemKind.Break) ||
                    (_truncated && l == _lineCount - 1);
                alignment = float.IsFinite(_maxWidth) && !last && Justify(ref line, boxRight - boxLeft) ? TextAlignment.Left : TextAlignment.Start;
            }
            alignment = alignment switch
            {
                TextAlignment.Start => line.IsRightToLeft ? TextAlignment.Right : TextAlignment.Left,
                TextAlignment.End => line.IsRightToLeft ? TextAlignment.Left : TextAlignment.Right,
                var other => other,
            };
            var left = alignment switch
            {
                TextAlignment.Right => boxRight - line.Width,
                TextAlignment.Center => boxLeft + ((boxRight - boxLeft - line.Width) / 2),
                _ => boxLeft,
            };
            line = line with { Left = left };
            for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++) _runs[r] = _runs[r] with { X = _runs[r].X + left };
        }
    }

    /// <summary>
    /// Widens a line to <paramref name="width"/>: the clusters it may widen after (spaces between words, and Chinese,
    /// Japanese and Korean characters but the last) each get an equal share of the room left, added to their last
    /// glyph's advance, and what follows them moves along. Only text after the line's last tab widens, so tabs stay at
    /// their stops. False, leaving the line as it is, if it has no such cluster or is already as wide.
    /// </summary>
    private bool Justify(ref TextLine line, float width)
    {
        var room = width - line.Width;
        if (!(room > Tolerance)) return false;
        // The text that doesn't hang, and its last cluster, after which nothing widens.
        var end = line.End;
        while (end > line.Start && IsHanging(end - 1)) end--;
        if (end == line.Start) return false;
        var lastCluster = end - 1;
        while (lastCluster > line.Start && (_flags[lastCluster] & ClusterStart) == 0) lastCluster--;
        var from = line.Start;
        for (var u = end - 1; u >= line.Start; u--)
        {
            if (_items[_unitItems[u]].Kind != ItemKind.Tab) continue;
            from = u + 1;
            break;
        }

        var opportunities = 0;
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                if (EndsCluster(run, g) && Widens(_glyphClusters[g], from, lastCluster, end)) opportunities++;
            }
        }
        if (opportunities == 0) return false;
        var share = room / opportunities;
        var shift = 0f;
        for (var r = line.RunStart; r < line.RunStart + line.RunCount; r++)
        {
            var run = _runs[r];
            var added = 0f;
            for (var g = run.GlyphStart; g < run.GlyphStart + run.GlyphCount; g++)
            {
                _glyphs[g] = _glyphs[g] with { X = _glyphs[g].X + added };
                if (!EndsCluster(run, g) || !Widens(_glyphClusters[g], from, lastCluster, end)) continue;
                _glyphAdvances[g] += share;
                added += share;
            }
            _runs[r] = run with { X = run.X + shift, Width = run.Width + added };
            shift += added;
        }
        line = line with { Width = line.Width + shift };
        return true;
    }

    /// <summary>Whether glyph <paramref name="g"/> of a run is the last, left to right, of its cluster.</summary>
    private bool EndsCluster(in TextLayoutRun run, int g) =>
        g + 1 == run.GlyphStart + run.GlyphCount || _glyphClusters[g + 1] != _glyphClusters[g];

    /// <summary>
    /// Whether a justified line widens after the cluster at <paramref name="cluster"/>: a space between words, or a
    /// character of the scripts written without them, from <paramref name="from"/> on, unless it is the line's last
    /// cluster or hangs.
    /// </summary>
    private bool Widens(int cluster, int from, int lastCluster, int end)
    {
        if (cluster < from || cluster >= end) return false;
        var c = _text.Span[cluster];
        if (c is ' ' or '\u00A0') return cluster != lastCluster;
        if (cluster == lastCluster) return false;
        return CharacterData.Get(Utf16.CodePointAt(_text.Span, cluster, out _)).LineBreakClass is LineBreakClass.ID or LineBreakClass.CJ or
            LineBreakClass.H2 or LineBreakClass.H3 or LineBreakClass.JL or LineBreakClass.JV or LineBreakClass.JT;
    }

    private static void Grow<T>(ref T[] array, int length)
    {
        if (array.Length < length) Array.Resize(ref array, Math.Max(length, array.Length * 2));
    }

    // ---- Types ----

    /// <param name="ContentEnd">Where the text ends before the paragraph separator, if it has one.</param>
    private readonly record struct Paragraph(int Start, int ContentEnd, int End, byte Level);

    private enum ItemKind : byte
    {
        Text,
        Tab,
        Break,
        Object,
    }

    private record struct Item(int Start, int End, Script Script, byte Level, TextStyle Style, Typeface? Typeface, ItemKind Kind,
        float TabInterval, int GlyphStart, int GlyphCount, int Paint, TextDecoration Decoration, float BaselineShift, int Object);

    private readonly record struct ShapedGlyph(ushort Id, int Cluster, float Advance, float X, float Y);

    private record struct LogicalRun(int Start, int End, int Item, byte Level, int GlyphStart, float Width);

    /// <summary>The shaper, bidi algorithm and scratch buffers the layouts of a thread share.</summary>
    private sealed class LayoutContext
    {
        public TextShaper Shaper { get; } = new();

        public BidiParagraph Bidi { get; } = new();

        public ItemKind[] UnitKinds = [];
        public int[] UnitFaces = [];
        public int[] UnitStyles = [];
        public byte[] LineLevels = [];
        public LogicalRun[] LogicalRuns = [];
        public byte[] RunLevels = [];
        public int[] Order = [];

        public void GrowUnits(int length)
        {
            TextBuffers.Fit(ref UnitKinds, length);
            TextBuffers.Fit(ref UnitFaces, length);
            TextBuffers.Fit(ref UnitStyles, length);
        }

        public void GrowLine(int length)
        {
            TextBuffers.Fit(ref LineLevels, length);
            TextBuffers.Fit(ref LogicalRuns, length);
            TextBuffers.Fit(ref RunLevels, length);
            TextBuffers.Fit(ref Order, length);
        }
    }
}
