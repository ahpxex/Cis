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
    // The text a glyph run being made shows, and its glyphs' clusters in it (see RunText).
    private char[] _runText = [];
    private int[] _runClusters = [];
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
    /// for the fonts' own height: the largest ascent, descent and line gap, those of the font a style asks for counted
    /// where its text falls back to another's glyphs, so a line of them is no shorter than one beside it (or than an
    /// empty box before they were typed).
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
                if (_glyphRuns[r] is not { } glyphRun)
                {
                    var length = RunText(run);
                    var text = _runText.AsSpan(0, length);
                    var clusters = _runClusters.AsSpan(0, run.GlyphCount);
                    glyphRun = _glyphRuns[r] = TakeDrawnRun(run, text, clusters)
                        ?? context.CreateGlyphRun(run.Typeface, run.FontSize, _glyphs.AsSpan(run.GlyphStart, run.GlyphCount), text, clusters);
                }
                context.DrawGlyphRun(glyphRun, new Point(origin.X + run.X, origin.Y + line.Baseline - run.BaselineShift), brush);
            }
        }
    }

    /// <summary>
    /// Writes the text <paramref name="run"/>'s glyphs show into <see cref="_runText"/>, and each glyph's cluster in it into
    /// <see cref="_runClusters"/>; returns the text's length. It is the run's characters, and the ellipsis's after them
    /// where the run ends in one: ellipsis glyphs belong to the cluster at the cut, the run's end, whose characters
    /// aren't shown.
    /// </summary>
    private int RunText(in TextLayoutRun run)
    {
        var length = run.End - run.Start;
        TextBuffers.Fit(ref _runClusters, run.GlyphCount);
        var ellipsis = false;
        for (var g = 0; g < run.GlyphCount; g++)
        {
            var cluster = _glyphClusters[run.GlyphStart + g] - run.Start;
            ellipsis |= cluster >= length;
            _runClusters[g] = Math.Clamp(cluster, 0, length);
        }
        TextBuffers.Fit(ref _runText, length + 1);
        _text.Span[run.Start..run.End].CopyTo(_runText);
        if (ellipsis) _runText[length++] = EllipsisCharacter;
        return length;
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
        float TabInterval, int GlyphStart, int GlyphCount, int Paint, TextDecoration Decoration, float BaselineShift, int Object, Typeface? Asked);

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
