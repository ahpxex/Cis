using System.Collections.Immutable;
using Cis.Graphics;

namespace Cis.Text;

/// <summary>
/// A <see cref="FlowDocument"/> laid out in a column of a given width: its blocks one under another (the flow, which a
/// scrolling reader shows a window of), and cut into pages of a given height at line boundaries (which a paging reader
/// shows one or two of). Both are views of the same flow: a page is a list of <see cref="FlowSlice"/>s, stretches of
/// the flow set one under another, so positions, hit tests and selections are worked out in the flow and mapped.
/// </summary>
/// <remarks>
/// <para>
/// Making one shapes nothing; <see cref="Prepare"/> shapes all its text, which is the slow part (tens of milliseconds
/// for a long chapter), so a reader makes and prepares the layout of a chapter off the UI thread, then hands it over.
/// Changing <see cref="Width"/> afterwards only breaks lines again (a few milliseconds for a long chapter), and
/// <see cref="PageHeight"/> only cuts the pages again: both are fine on the UI thread as a window is resized. Another
/// font or size is another layout. Not thread-safe: one thread at a time uses a layout.
/// </para>
/// <para>
/// Pages are cut where a line ends (or a table's row, or around an image), keeping at least two lines of a paragraph
/// at the foot of a page and two at the head of the next where it has enough, and a heading with what follows it;
/// a page always takes something, so a page shorter than a line still advances. The space between blocks is left out
/// at the top of a page.
/// </para>
/// </remarks>
public sealed partial class FlowDocumentLayout
{
    /// <summary>Space between a list item's marker and its text, in ems of the marker's size.</summary>
    private const float MarkerGap = 0.5f;

    /// <summary>The space inside a table's cells, in ems of the body text: across and down.</summary>
    private const float CellPaddingX = 0.4f, CellPaddingY = 0.2f;

    private const int Orphans = 2, Widows = 2;

    private readonly Box[] _boxes;
    private readonly float _em;
    private readonly List<TextLayout> _drawn = new();
    private readonly List<Rect> _scratch = new();
    private readonly List<Rect> _flowScratch = new();
    // The index of each block's first line among the flow's, and the flow's line count after the last block.
    private readonly int[] _firstLine;
    private float _width;
    private float _pageHeight;
    private bool _arranged;
    private float _height;
    private ImmutableArray<FlowPage> _pages;

    /// <param name="width">The width of the column, in logical units (see <see cref="Width"/>).</param>
    /// <param name="pageHeight">The height of a page (see <see cref="PageHeight"/>).</param>
    public FlowDocumentLayout(FlowDocument document, FontLibrary fonts, FlowSettings settings, float width, float pageHeight)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(settings);
        Document = document;
        Settings = settings;
        _em = settings.Size;
        Width = width;
        PageHeight = pageHeight;
        var styles = new StyleCache(fonts, settings, document.Language);
        _boxes = new Box[document.Blocks.Length];
        _firstLine = new int[_boxes.Length + 1];
        for (var i = 0; i < _boxes.Length; i++)
        {
            _boxes[i] = document.Blocks[i] switch
            {
                TextBlock text => new TextBox(text, styles, settings, fonts),
                ImageBlock image => new ImageBox(image.Image),
                RuleBlock rule => new RuleBox(rule.Width),
                TableBlock table => new TableBox(table, styles, settings, fonts),
                var other => throw new ArgumentException($"{other.GetType().Name} isn't a block this layout knows.", nameof(document)),
            };
        }
    }

    public FlowDocument Document { get; }

    public FlowSettings Settings { get; }

    /// <summary>The width of the column the blocks are set in, in logical units.</summary>
    public float Width
    {
        get => _width;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A width is finite and not negative.");
            if (value == _width) return;
            _width = value;
            _arranged = false;
        }
    }

    /// <summary>
    /// The height of a page, in logical units: what <see cref="Pages"/> are cut to, and what an image is scaled down to
    /// fit within, in the flow too (a scrolling reader gives its viewport's height).
    /// </summary>
    public float PageHeight
    {
        get => _pageHeight;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "A page's height is positive and finite.");
            if (value == _pageHeight) return;
            _pageHeight = value;
            _arranged = false;
        }
    }

    /// <summary>The height of the flow: all the blocks, one under another.</summary>
    public float Height
    {
        get
        {
            Arrange();
            return _height;
        }
    }

    /// <summary>The pages, cut from the flow at the current width and page height.</summary>
    public ImmutableArray<FlowPage> Pages
    {
        get
        {
            Arrange();
            if (_pages.IsDefault) _pages = Paginate();
            return _pages;
        }
    }

    /// <summary>Shapes and lays out all the text now, rather than when it is first needed: for a layout made off the UI thread.</summary>
    public void Prepare() => _ = Pages;

    /// <summary>Where block <paramref name="index"/> is in the flow: its box, without the space around it.</summary>
    public Rect GetBlockBounds(int index)
    {
        Arrange();
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _boxes.Length);
        var box = _boxes[index];
        return new Rect(box.Left, box.Top, box.ContentWidth, box.Height);
    }

    /// <summary>The page the text at <paramref name="offset"/> is on (a position the reader was at, a bookmark).</summary>
    public int PageOf(int offset)
    {
        var pages = Pages;
        offset = Math.Clamp(offset, 0, Document.Text.Length);
        for (var i = pages.Length - 1; i > 0; i--)
        {
            if (pages[i].Start <= offset) return i;
        }
        return 0;
    }

    // ---- Laying out ----

    private void Arrange()
    {
        if (_arranged) return;
        var top = 0f;
        var below = 0f;
        for (var i = 0; i < _boxes.Length; i++)
        {
            var box = _boxes[i];
            var spacing = Document.Blocks[i].Spacing;
            if (i > 0) top += Math.Max(below, spacing.Above * _em);
            box.Left = spacing.Left * _em;
            box.ContentWidth = Math.Max(0, _width - ((spacing.Left + spacing.Right) * _em));
            box.Arrange(this);
            box.Top = top;
            top += box.Height;
            below = spacing.Below * _em;
            _firstLine[i + 1] = _firstLine[i] + box.PieceCount;
        }
        _height = top;
        _pages = default;
        _arranged = true;
    }

    // ---- Cutting pages ----

    private ImmutableArray<FlowPage> Paginate()
    {
        var pages = ImmutableArray.CreateBuilder<FlowPage>();
        var slices = ImmutableArray.CreateBuilder<FlowSlice>();
        // The flow's y that the page's top is at.
        var anchor = 0f;
        var height = _pageHeight;

        void NewPage()
        {
            if (slices.Count == 0) return;
            pages.Add(new FlowPage(pages.Count, StartOf(slices[0]), slices.ToImmutable()));
            slices.Clear();
        }

        void Place(int block, int first, int count)
        {
            var box = _boxes[block];
            var top = box.Top + box.PieceTop(first);
            var bottom = box.Top + box.PieceBottom(first + count - 1);
            if (slices.Count == 0) anchor = top;
            slices.Add(new FlowSlice(block, first, count, top, bottom, top - anchor));
        }

        // Whether the flow from top (where an empty page would start) down to bottom fits on the page started.
        bool Fits(float top, float bottom) => bottom - (slices.Count == 0 ? top : anchor) <= height + 0.01f;

        for (var b = 0; b < _boxes.Length; b++)
        {
            var box = _boxes[b];
            var block = Document.Blocks[b];
            if (block.Spacing.PageBreakBefore) NewPage();
            var pieces = box.PieceCount;
            // A heading goes over with what follows it, when the two don't fit together.
            if (block.Spacing.KeepWithNext && slices.Count > 0 && pieces > 0 && !Fits(box.Top, KeptBottom(b, 0)) && FitsOnEmptyPage(b)) NewPage();
            for (var first = 0; first < pieces;)
            {
                // How many pieces from first fit on this page.
                var count = 0;
                var top = box.Top + box.PieceTop(first);
                while (first + count < pieces && Fits(top, box.Top + box.PieceBottom(first + count))) count++;
                if (first + count == pieces)
                {
                    Place(b, first, count);
                    break;
                }
                if (box.KeepsLinesTogether)
                {
                    // At least two lines at the foot of a page, and two at the head of the next.
                    var remaining = pieces - first;
                    if (count > 0 && remaining - count < Widows && remaining >= Orphans + Widows) count = remaining - Widows;
                    if (count > 0 && count < Orphans && remaining >= Orphans) count = 0;
                }
                if (count == 0 && slices.Count == 0) count = 1; // A page always takes something.
                if (count > 0) Place(b, first, count);
                first += count;
                NewPage();
            }
        }
        NewPage();
        if (pages.Count == 0) pages.Add(new FlowPage(0, 0, []));
        return pages.ToImmutable();
    }

    /// <summary>
    /// The flow's y down to which block <paramref name="block"/> must fit to be kept with the next: the end of its first
    /// pieces from <paramref name="depth"/> on, and, for a block kept with the next, all of it and the next's start.
    /// </summary>
    private float KeptBottom(int block, int depth)
    {
        var box = _boxes[block];
        // A block that starts a page of its own is never on one with what is before it.
        var keep = Document.Blocks[block].Spacing.KeepWithNext && depth < 4 && block + 1 < _boxes.Length &&
            !Document.Blocks[block + 1].Spacing.PageBreakBefore;
        if (keep && box.PieceCount > 0) return KeptBottom(block + 1, depth + 1);
        if (box.PieceCount == 0) return box.Top;
        var lines = box.KeepsLinesTogether ? Math.Min(Orphans, box.PieceCount) : 1;
        return box.Top + box.PieceBottom(lines - 1);
    }

    /// <summary>Whether a block kept with the next fits with its start on a page of its own: if not, moving it gains nothing.</summary>
    private bool FitsOnEmptyPage(int block) => KeptBottom(block, 0) - _boxes[block].Top <= _pageHeight;

    private int StartOf(FlowSlice slice) => Document.BlockStart(slice.Block) + _boxes[slice.Block].PieceStart(slice.First);

    // ---- Drawing ----

    /// <summary>
    /// Draws the part of the flow from <paramref name="top"/> to <paramref name="bottom"/> (as a scrolling reader shows
    /// it), with the flow's top left at <paramref name="origin"/>. Call <see cref="FinishDrawing"/> once the frame's
    /// drawing is done.
    /// </summary>
    public void Draw(DrawingContext context, Point origin, float top, float bottom, FlowPaint paint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(paint);
        Arrange();
        for (var b = FirstBlockBelow(top); b < _boxes.Length && _boxes[b].Top < bottom; b++)
        {
            var box = _boxes[b];
            var first = 0;
            while (first < box.PieceCount - 1 && box.Top + box.PieceBottom(first) <= top) first++;
            var last = first;
            while (last < box.PieceCount - 1 && box.Top + box.PieceTop(last + 1) < bottom) last++;
            if (box.PieceCount > 0) box.Draw(this, context, new Point(origin.X + box.Left, origin.Y + box.Top), first, last - first + 1, paint);
        }
    }

    /// <summary>Draws <paramref name="page"/> with its top left at <paramref name="origin"/>. Call <see cref="FinishDrawing"/> once the frame's drawing is done.</summary>
    public void DrawPage(DrawingContext context, Point origin, FlowPage page, FlowPaint paint)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(paint);
        Arrange();
        foreach (var slice in page.Slices)
        {
            var box = _boxes[slice.Block];
            var y = origin.Y + slice.PageTop - slice.FlowTop + box.Top;
            box.Draw(this, context, new Point(origin.X + box.Left, y), slice.First, slice.Count, paint);
        }
    }

    /// <summary>
    /// Ends a frame's drawing: releases, to the context's recycler, the glyph runs of text broken again that the frame
    /// didn't draw (see <see cref="TextLayout.FinishDrawing"/>). A layout drawn into several display lists may instead
    /// be finished after each, as long as every list it is in is recorded again (before it is drawn) once its lines
    /// are broken again: when <see cref="Width"/> or <see cref="PageHeight"/> changes.
    /// </summary>
    public void FinishDrawing(DrawingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        foreach (var layout in _drawn) layout.FinishDrawing(context);
        _drawn.Clear();
        foreach (var box in _boxes) box.Drawn = false;
    }

    /// <summary>Notes that a box drew its text this frame, for <see cref="FinishDrawing"/>.</summary>
    private void Drew(Box box)
    {
        if (box.Drawn) return;
        box.Drawn = true;
        box.AddLayouts(_drawn);
    }

    private int FirstBlockBelow(float y)
    {
        var low = 0;
        var high = _boxes.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (_boxes[middle].Top + _boxes[middle].Height <= y) low = middle + 1;
            else high = middle;
        }
        return low;
    }
}

/// <summary>
/// A stretch of the flow set on a page: pieces <see cref="First"/> to <see cref="First"/> + <see cref="Count"/> of
/// block <see cref="Block"/> (lines, a table's rows, or the block whole), which run from <see cref="FlowTop"/> to
/// <see cref="FlowBottom"/> in the flow, set from <see cref="PageTop"/> on the page.
/// </summary>
public readonly record struct FlowSlice(int Block, int First, int Count, float FlowTop, float FlowBottom, float PageTop);

/// <summary>A page of a <see cref="FlowDocumentLayout"/>: the slices of the flow on it, and the offset its text starts at.</summary>
public sealed class FlowPage(int index, int start, ImmutableArray<FlowSlice> slices)
{
    public int Index { get; } = index;

    /// <summary>The offset in the document of the first text on the page.</summary>
    public int Start { get; } = start;

    public ImmutableArray<FlowSlice> Slices { get; } = slices;
}

/// <summary>
/// How a <see cref="FlowDocumentLayout"/> is drawn: the brushes its spans' paints pick, the brush of its rules, and
/// the images, which the caller decodes (only those to be seen) and keeps.
/// </summary>
/// <param name="palette">The brushes, by paint; at least as many as the document's spans use.</param>
/// <param name="rule">The brush rules are drawn with.</param>
/// <param name="placeholder">What an image not yet decoded is drawn as.</param>
/// <param name="images">
/// The decoded image for a source to draw at a size (in the layout's units, before any scale the drawing has), or null
/// while it isn't (yet). Knowing the size, the app can give the image at the pixels it shows at: one much larger is
/// sampled down by the renderer, which aliases it.
/// </param>
public sealed class FlowPaint(Brush[] palette, Brush rule, Brush placeholder, Func<ImageSource, Size, Bitmap?> images)
{
    private readonly Func<ImageSource, Size, Bitmap?> _images = images ?? throw new ArgumentNullException(nameof(images));

    public Brush[] Palette { get; } = palette ?? throw new ArgumentNullException(nameof(palette));

    public Brush Rule { get; } = rule;

    public Brush Placeholder { get; } = placeholder;

    internal void DrawImage(DrawingContext context, ImageSource image, Rect bounds)
    {
        if (_images(image, bounds.Size) is { } bitmap) context.DrawBitmap(bitmap, bounds);
        else context.FillRectangle(bounds, Placeholder);
    }
}
