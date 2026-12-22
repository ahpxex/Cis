using Cis.Graphics;
using Cis.Platform;
using Cis.Reactive;
using Cis.Text;

namespace Cis.UI;

/// <summary>How a <see cref="FlowDocumentReader"/> shows its document.</summary>
public enum ReadingMode
{
    /// <summary>A page at a time (or two side by side), turned with the keys, a swipe or the wheel.</summary>
    Paged,

    /// <summary>The whole document as one column, scrolled.</summary>
    Scroll,
}

/// <summary>How many pages a paged <see cref="FlowDocumentReader"/> shows side by side.</summary>
public enum PageSpread
{
    /// <summary>Two where the reader is wider than it is tall and each page still holds a comfortable line; else one.</summary>
    Auto,

    /// <summary>One page.</summary>
    One,

    /// <summary>Two pages side by side, like an open book.</summary>
    Two,
}

/// <summary>Which way a paged <see cref="FlowDocumentReader"/>'s pages follow one another, as a book's are bound.</summary>
public enum PageProgression
{
    /// <summary>The next page is to the right, as in a book in English: a spread's first page is its left one.</summary>
    LeftToRight,

    /// <summary>The next page is to the left, as in a book in Arabic, Hebrew or vertical Japanese: a spread's first page is its right one.</summary>
    RightToLeft,
}

/// <summary>
/// Shows a <see cref="FlowDocumentLayout"/> to read: a page at a time, or two side by side, turned with a slide; or as
/// a column that scrolls. Text can be selected with the pointer and copied, and assistive technology reads all of it.
/// </summary>
/// <remarks>
/// <para>
/// The reader sets the layout's <see cref="FlowDocumentLayout.Width"/> and <see cref="FlowDocumentLayout.PageHeight"/>
/// to fit itself, which only breaks lines again; shaping the text (<see cref="FlowDocumentLayout.Prepare"/>) is the
/// app's to do, off the UI thread, before it hands the layout over. From then on the layout is the reader's, on the UI
/// thread, until another one replaces it.
/// </para>
/// <para>
/// Where the reader is is an offset in the document (<see cref="Position"/>): the start of the page shown, or of the
/// line at the top of the column. It changes only when the user moves (turns a page, scrolls) or the app sets it: laid
/// out again at another size or in the other mode, the reader shows the page or line holding the same offset, so
/// resizing a window back and forth never drifts.
/// </para>
/// <para>
/// Each page shown is its own element, drawn once and kept: turning a page slides the pages already drawn, and draws
/// only the one coming in. A scrolled column draws the lines in view and a view's height around them, and draws again
/// only once scrolling leaves those.
/// </para>
/// </remarks>
public sealed partial class FlowDocumentReader : Element
{
    /// <summary>How long a page takes to slide into place after a turn.</summary>
    public static readonly TimeSpan TurnDuration = TimeSpan.FromMilliseconds(280);

    // Easing out as a cube, 1 - (1 - t)³, exactly: quick to leave, gentle to settle.
    private static readonly Easing s_turnEasing = Easing.CubicBezier(1 / 3f, 1, 2 / 3f, 1);

    private static readonly Func<ImageSource, Size, Bitmap?> s_noImages = static (_, _) => null;

    private readonly PageStrip _strip;
    private readonly ColumnScroller _scroller;
    private readonly Signal<int> _page = new(0);
    private readonly Signal<int> _pageCount = new(1);
    private readonly Signal<int> _pagesShown = new(1);
    private readonly Action<float> _onSlid;
    private readonly Action _onSlideArrived;
    private readonly Action<FrameTiming> _onEdgeScroll;
    private readonly Action _onLayoutUpdated;
    private readonly List<Rect> _rects = new();

    private FlowDocumentLayout? _layout;
    private ReadingMode _mode;
    private PageSpread _spread;
    private PageProgression _pageProgression;
    private Thickness _pageMargins = new(48, 40);
    private float _maxColumnWidth = float.PositiveInfinity;
    private Brush[]? _palette;
    private Func<ImageSource, Size, Bitmap?> _images = s_noImages;
    private int _position;

    // Set out by the last arrange: how many pages a spread has, each page's box, the column in it, and the layout's
    // width and page height.
    private int _pagesPerSpread = 1;
    private float _pageWidth;
    private float _pageHeight;
    private float _columnX;
    // The spread shown (its first page is _spread * _pagesPerSpread), and whether the position is still to be shown.
    private int _spreadIndex;
    private bool _restore = true;
    private bool _arranging;

    // How far the pages are drawn from their place (to the right when positive), as they slide or are dragged; and
    // what slides them into place after a turn, or back after a swipe that didn't turn them (motion, so straight there
    // while the user asks for less), made while the reader is in a window: out of one, pages don't slide.
    private float _slide;
    private Animation<float>? _slider;
    private Window? _layoutWindow;
    private bool _geometryChanged;

    // What the pages were drawn with, kept while the theme, foreground, palette and images stay the same.
    private FlowPaint? _paint;
    private Brush _paintForeground;
    private Theme? _paintTheme;
    // What text is drawn with again in a color of its own (selected text, in a theme with a selection foreground; a
    // highlight's), one for each color, made from the paint they were made from.
    private readonly List<(Brush Foreground, FlowPaint Paint)> _foregroundPaints = new();
    private FlowPaint? _foregroundPaintsFrom;

    public FlowDocumentReader()
    {
        Focusable = true;
        ClipToBounds = true;
        _onSlid = OnSlid;
        _onSlideArrived = OnSlideArrived;
        _onEdgeScroll = OnEdgeScrollFrame;
        _onLayoutUpdated = OnWindowLayoutUpdated;
        _client = new Client(this);
        _strip = new PageStrip(this);
        _scroller = new ColumnScroller(this) { IsVisible = false };
        AddChild(_strip);
        AddChild(_scroller);
    }

    /// <summary>Raised when the user moves through the document (turns a page, scrolls), with the new <see cref="Position"/>.</summary>
    public event Action<int>? PositionChanged;

    /// <summary>
    /// Raised when the user turns past the last page (+1) or back before the first (-1), or pages or scrolls on past an
    /// end of a scrolled column (a swipe begun at the end pulled on past it, the wheel turned on after resting there):
    /// where an app goes on to the next part of a book, or back to the one before.
    /// </summary>
    public event Action<int>? TurnedPast;

    /// <summary>The document laid out, prepared by the app; null for none.</summary>
    /// <remarks>
    /// Setting another one clears the selection and shows <see cref="Position"/> in it, so set the position to where the
    /// new document is to open (its start, its end, a bookmark) along with it.
    /// </remarks>
    public FlowDocumentLayout? Layout
    {
        get => _layout;
        set
        {
            if (ReferenceEquals(_layout, value)) return;
            var document = _layout?.Document;
            _layout = value;
            // Laid out again (another font, another size), the document's links are the same ones.
            if (!ReferenceEquals(document, value?.Document)) RetireLinkNodes();
            EndSlide();
            _selecting = false;
            StopEdgeDrag();
            _selectionAnchor = _selectionActive = 0;
            _restore = true;
            InvalidateDrawings();
            _scroller.ContentChanged();
            InvalidateArrange();
            NotifyTextInputChanged(TextInputChanges.Text | TextInputChanges.Selection);
            NotifyAccessibilityChanged(AccessibilityChanges.Value | AccessibilityChanges.Selection);
        }
    }

    /// <summary>Whether the reader shows pages or a scrolled column.</summary>
    public ReadingMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            EndSlide();
            StopEdgeDrag();
            _strip.IsVisible = value == ReadingMode.Paged;
            _scroller.IsVisible = value == ReadingMode.Scroll;
            _restore = true;
            InvalidateDrawings();
            InvalidateArrange();
        }
    }

    /// <summary>How many pages to show side by side.</summary>
    public PageSpread Spread
    {
        get => _spread;
        set
        {
            if (_spread == value) return;
            _spread = value;
            _restore = true;
            InvalidateArrange();
        }
    }

    /// <summary>
    /// Which way the pages follow one another: in a spread, and as they turn. Turning on is what the arrow key towards
    /// the next page does, and a swipe that pulls it in; the other keys, the wheel and <see cref="TurnPage"/> go on
    /// and back whichever way pages run. A scrolled column is the same either way.
    /// </summary>
    public PageProgression PageProgression
    {
        get => _pageProgression;
        set
        {
            if (_pageProgression == value) return;
            _pageProgression = value;
            EndSlide();
            _strip.InvalidateArrange();
            InvalidateArrange();
        }
    }

    /// <summary>The way pages run, across the screen: 1 when the next is to the right, -1 when it is to the left.</summary>
    private int Flow => _pageProgression == PageProgression.RightToLeft ? -1 : 1;

    /// <summary>Where in a spread, from the left, its <paramref name="page"/>th page (0 for the first) is.</summary>
    private int Slot(int page) => Flow > 0 ? page : _pagesPerSpread - 1 - page;

    /// <summary>
    /// The space around the text: on each page, or, scrolled, above the first line, below the last, and at least at
    /// each side of the column.
    /// </summary>
    public Thickness PageMargins
    {
        get => _pageMargins;
        set
        {
            if (_pageMargins == value) return;
            _pageMargins = value;
            _restore = true;
            InvalidateDrawings();
            _scroller.ContentChanged();
            InvalidateArrange();
        }
    }

    /// <summary>The widest the column of text gets, so lines stay easy to read; it is centered in the room it has.</summary>
    public float MaxColumnWidth
    {
        get => _maxColumnWidth;
        set
        {
            if (!(value > 0)) throw new ArgumentOutOfRangeException(nameof(value), value, "A column's width is positive.");
            if (_maxColumnWidth == value) return;
            _maxColumnWidth = value;
            _restore = true;
            InvalidateArrange();
        }
    }

    /// <summary>
    /// The brushes the document's spans' paints pick (see <see cref="SpanStyle.Paint"/>); without them, the
    /// foreground for every paint.
    /// </summary>
    public IReadOnlyList<Brush>? Palette
    {
        get => _palette;
        set
        {
            _palette = value is null ? null : [.. value];
            _paint = null;
            InvalidateDrawings();
        }
    }

    /// <summary>
    /// The decoded image for a source to draw at a size (in logical units), or null while there is none (a placeholder
    /// shows): the app decodes the images the reader asks for, shrunk to the pixels they show at (the size times the
    /// window's <see cref="Window.Scale"/>), and keeps a few. Reactive values it reads have the pages that asked drawn
    /// again when they change, so an image decoded later shows once it is ready.
    /// </summary>
    public Func<ImageSource, Size, Bitmap?> Images
    {
        get => _images;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_images, value)) return;
            _images = value;
            _paint = null;
            InvalidateDrawings();
        }
    }

    /// <summary>
    /// Where the reader is: the offset in the document of the first text shown (where the page shown starts, or the
    /// line at the top of the column). Setting it shows the page or line holding that offset.
    /// </summary>
    public int Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (_position == value) return;
            EndSlide();
            _position = value;
            _restore = true;
            InvalidateArrange();
        }
    }

    /// <summary>The page shown (the first of the two side by side), or the page of <see cref="Position"/> when scrolled; from 0.</summary>
    public IReadOnlySignal<int> Page => _page;

    /// <summary>How many pages the document has at the current size; at least one.</summary>
    public IReadOnlySignal<int> PageCount => _pageCount;

    /// <summary>
    /// How many pages are shown side by side now: 1 or 2. It changes with the reader's size without <see cref="Page"/>
    /// or <see cref="PageCount"/> having to, so what is worked out from it (how many pages are left) follows it.
    /// </summary>
    public IReadOnlySignal<int> PagesShown => _pagesShown;

    /// <summary>
    /// Turns <paramref name="direction"/> spreads on (positive) or back (negative), sliding the pages into place;
    /// returns whether it turned. Past either end it doesn't, and raises <see cref="TurnedPast"/>.
    /// </summary>
    public bool TurnPage(int direction)
    {
        if (direction == 0 || _layout is null || _mode != ReadingMode.Paged) return false;
        var target = _spreadIndex + Math.Sign(direction);
        if (target < 0 || target >= SpreadCount())
        {
            TurnedPast?.Invoke(Math.Sign(direction));
            return false;
        }
        GoToSpread(target, animate: true);
        return true;
    }

    // ---- Layout ----------------------------------------------------------------------------------------------

    protected override Size MeasureOverride(Size available)
    {
        _strip.Measure(available);
        _scroller.Measure(available);
        return new Size(float.IsFinite(available.Width) ? available.Width : 0, float.IsFinite(available.Height) ? available.Height : 0);
    }

    protected override void ArrangeOverride(Rect content)
    {
        _arranging = true;
        try
        {
            if (_mode == ReadingMode.Paged) ArrangePages(content);
            else ArrangeColumn(content);
        }
        finally
        {
            _arranging = false;
        }
        _geometryChanged = true;
    }

    private void ArrangePages(Rect content)
    {
        var margins = _pageMargins;
        var per = TwoPages(content) ? 2 : 1;
        if (per != _pagesPerSpread)
        {
            _pagesPerSpread = per;
            _restore = true;
        }
        _pageWidth = MathF.Max(0, content.Width / _pagesPerSpread);
        var textWidth = MathF.Max(0, _pageWidth - margins.Left - margins.Right);
        var column = MathF.Min(textWidth, _maxColumnWidth);
        _columnX = Snap(margins.Left + ((textWidth - column) / 2));
        _pageHeight = MathF.Max(1, content.Height - margins.Top - margins.Bottom);
        if (_layout is { } layout)
        {
            if (layout.Width != column || layout.PageHeight != _pageHeight)
            {
                layout.Width = column;
                layout.PageHeight = _pageHeight;
                _restore = true;
                InvalidateDrawings();
            }
            var spreads = SpreadCount();
            if (_restore)
            {
                _restore = false;
                ShowSpread(Math.Min(layout.PageOf(_position) / _pagesPerSpread, spreads - 1));
            }
            else if (_spreadIndex >= spreads)
            {
                ShowSpread(spreads - 1);
            }
        }
        _strip.Arrange(content);
    }

    private void ArrangeColumn(Rect content)
    {
        var margins = _pageMargins;
        _pagesPerSpread = 1;
        var textWidth = MathF.Max(0, content.Width - margins.Left - margins.Right);
        var column = MathF.Min(textWidth, _maxColumnWidth);
        _columnX = Snap(margins.Left + ((textWidth - column) / 2));
        _pageHeight = MathF.Max(1, content.Height - margins.Top - margins.Bottom);
        if (_layout is { } layout && (layout.Width != column || layout.PageHeight != _pageHeight))
        {
            layout.Width = column;
            layout.PageHeight = _pageHeight;
            _restore = true;
            InvalidateDrawings();
            _scroller.ContentChanged();
        }
        _scroller.Arrange(content);
        if (_layout is { } shown && _restore)
        {
            _restore = false;
            // The line holding the position at the top of the column, below the top margin as at the start.
            var line = shown.GetLineIndex(_position);
            _scroller.Offset = new Point(0, shown.GetLineBounds(line).Top);
        }
    }

    /// <summary>Whether to show two pages side by side in <paramref name="content"/>.</summary>
    private bool TwoPages(Rect content)
    {
        switch (_spread)
        {
            case PageSpread.One:
                return false;
            case PageSpread.Two:
                return true;
            default:
                if (_layout is null || content.Width < content.Height * 1.2f) return false;
                // Each page's column holds a comfortable line: some 22 ems of the body text.
                var text = (content.Width / 2) - _pageMargins.Left - _pageMargins.Right;
                return text >= 22 * _layout.Settings.Size;
        }
    }

    private int SpreadCount() => _layout is null ? 1 : Math.Max(1, (_layout.Pages.Length + _pagesPerSpread - 1) / _pagesPerSpread);

    /// <summary>Rounds a length in the reader to the device pixels, so text drawn from it stays sharp.</summary>
    private float Snap(float value)
    {
        var scale = Window?.LayoutScale ?? 1;
        return MathF.Round(value * scale) / scale;
    }

    /// <summary>Has everything that draws the document draw again: its lines were broken again, or what they are drawn with changed.</summary>
    /// <remarks>
    /// Pages and the column finish their layout's drawing as they record (see <see cref="FlowDocumentLayout.FinishDrawing"/>),
    /// which is safe only if every list holding the layout's glyph runs is recorded again once its lines change: so
    /// every page, those out of view too.
    /// </remarks>
    private void InvalidateDrawings()
    {
        _strip.InvalidatePages();
        _scroller.InvalidateColumn();
    }

    // ---- Turning pages ---------------------------------------------------------------------------------------

    /// <summary>Shows spread <paramref name="index"/> at once.</summary>
    private void ShowSpread(int index)
    {
        _spreadIndex = Math.Max(0, index);
        _strip.Show(_spreadIndex);
    }

    private void GoToSpread(int index, bool animate)
    {
        if (_layout is not { } layout) return;
        var direction = Math.Sign(index - _spreadIndex);
        if (direction == 0) return;
        var width = _strip.Bounds.Width;
        // Where the new spread starts its slide: where it stood beside the old one, and what of a slide is left.
        var from = (direction * Flow * width) + _slide;
        var beside = Math.Abs(index - _spreadIndex) == 1;
        if (beside) _strip.Turn(direction, index);
        else _strip.Show(index);
        _spreadIndex = index;
        _position = layout.Pages[Math.Min(index * _pagesPerSpread, layout.Pages.Length - 1)].Start;
        _geometryChanged = true;
        if (animate && beside && width > 0) StartSlide(from);
        else EndSlide();
        _strip.InvalidateArrange();
        PositionChanged?.Invoke(_position);
    }

    private void StartSlide(float from)
    {
        if (_slider is not { } slider)
        {
            EndSlide();
            return;
        }
        slider.JumpTo(from);
        slider.Target = 0;
    }

    private void EndSlide()
    {
        _dragging = false;
        _slider?.JumpTo(0);
        if (_slide != 0)
        {
            _slide = 0;
            _strip.InvalidateArrange();
        }
    }

    /// <summary>Whether pages slide into place now.</summary>
    private bool Sliding => _slider is { IsMoving: true };

    /// <summary>Each frame of a slide: the pages move with it.</summary>
    private void OnSlid(float slide)
    {
        _slide = slide;
        _strip.InvalidateArrange();
    }

    /// <summary>The pages came to rest at the end of a slide.</summary>
    private void OnSlideArrived()
    {
        // A drag selecting text that turned the pages (at an edge) reaches onto them, now they rest.
        if (_selecting) PagesRestedUnderDrag();
    }

    // ---- The frame -------------------------------------------------------------------------------------------

    protected override void OnAttached()
    {
        base.OnAttached();
        _layoutWindow = Window;
        _layoutWindow?.LayoutUpdated += _onLayoutUpdated;
        _paint = null;
        if (Window is { } window)
        {
            _slider = new Animation<float>(window, 0, TurnDuration, s_turnEasing, static (from, to, t) => Interpolate.Number(from, to, t),
                "a reader's pages sliding into place")
            { IsMotion = true };
            _slider.ValueChanged += _onSlid;
            _slider.Arrived += _onSlideArrived;
        }
    }

    protected override void OnDetached()
    {
        EndSlide();
        _slider?.Dispose();
        _slider = null;
        StopEdgeDrag();
        _edgeTimer?.Dispose();
        _edgeTimer = null;
        _layoutWindow?.LayoutUpdated -= _onLayoutUpdated;
        _layoutWindow = null;
        base.OnDetached();
    }

    /// <summary>
    /// After each frame's layout: shows the page in <see cref="Page"/> (and the count and how many are side by side),
    /// and tells text input and assistive technology
    /// when the text moved on the screen.
    /// </summary>
    private void OnWindowLayoutUpdated()
    {
        // As one change, so what is worked out from them never sees some new and some old.
        Reactive.Reactive.Batch(this, static reader => reader.PublishPages());
        if (!_geometryChanged) return;
        _geometryChanged = false;
        NotifyTextInputChanged(TextInputChanges.Geometry);
        NotifyAccessibilityChanged(AccessibilityChanges.Layout);
    }

    private void PublishPages()
    {
        if (_layout is { } layout)
        {
            var pages = layout.Pages.Length;
            _pageCount.Value = pages;
            _page.Value = _mode == ReadingMode.Paged ? Math.Min(_spreadIndex * _pagesPerSpread, pages - 1) : layout.PageOf(_position);
        }
        else
        {
            _pageCount.Value = 1;
            _page.Value = 0;
        }
        _pagesShown.Value = _pagesPerSpread;
    }

    /// <summary>What the document is drawn with: the palette (or the foreground), the theme's rules and placeholders, and the images.</summary>
    private FlowPaint Paint()
    {
        var foreground = ContentForeground ?? InheritedForeground;
        if (_paint is not null && ReferenceEquals(_paintTheme, Theme) && _paintForeground == foreground) return _paint;
        _paintTheme = Theme;
        _paintForeground = foreground;
        var palette = _palette is { Length: > 0 } given ? given : [foreground];
        // Paints the document uses past the palette's end take the foreground too.
        if (_layout is not null)
        {
            var most = 0;
            foreach (var block in _layout.Document.Blocks) most = Math.Max(most, MostPaint(block));
            if (most >= palette.Length)
            {
                var wider = new Brush[most + 1];
                palette.CopyTo(wider, 0);
                for (var i = palette.Length; i < wider.Length; i++) wider[i] = foreground;
                palette = wider;
            }
        }
        _paint = new FlowPaint(palette, Theme.Border, Theme.ControlFill, _images);
        return _paint;
    }

    private static int MostPaint(Block block)
    {
        var most = 0;
        switch (block)
        {
            case TextBlock text:
                foreach (var span in text.Spans) most = Math.Max(most, span.Style.Paint);
                break;
            case TableBlock table:
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row) most = Math.Max(most, MostPaint(cell));
                }
                break;
        }
        return most;
    }

    private Brush SelectionBrush => IsFocused ? Theme.Selection : Theme.InactiveSelection;

    /// <summary>
    /// <paramref name="paint"/> with every paint and rule in <paramref name="foreground"/>: what text is drawn again with
    /// over what is drawn behind it in another color, the selection in a theme with a
    /// <see cref="Theme.SelectionForeground"/> or a highlight with a <see cref="TextHighlight.Foreground"/>. Kept for each
    /// color while the paint is the same.
    /// </summary>
    private FlowPaint ForegroundPaint(FlowPaint paint, Brush foreground)
    {
        // A few colors at most (the selection's, the highlights'); more is a list of highlights in ever new colors, kept
        // no longer than it is drawn with.
        const int Most = 8;
        if (!ReferenceEquals(_foregroundPaintsFrom, paint) || _foregroundPaints.Count >= Most)
        {
            _foregroundPaints.Clear();
            _foregroundPaintsFrom = paint;
        }
        foreach (var (color, made) in _foregroundPaints)
        {
            if (color == foreground) return made;
        }
        var palette = new Brush[paint.Palette.Length];
        Array.Fill(palette, foreground);
        var again = new FlowPaint(palette, foreground, paint.Placeholder, _images);
        _foregroundPaints.Add((foreground, again));
        return again;
    }

    /// <summary>Draws page <paramref name="index"/> (none past the ends) into <paramref name="context"/>, the highlights and the selection under its text.</summary>
    private void DrawPage(DrawingContext context, int index)
    {
        if (_layout is not { } layout || index < 0 || index >= layout.Pages.Length) return;
        var page = layout.Pages[index];
        var origin = new Point(_columnX, _pageMargins.Top);
        if (_highlights.Count > 0)
        {
            var (pageStart, pageEnd) = PageRange(layout, index);
            DrawHighlights(context, layout, page, origin, pageStart, pageEnd);
        }
        var (start, end) = SelectionRange;
        var selected = Theme.SelectionForeground;
        if (end > start)
        {
            _rects.Clear();
            layout.GetSelectionBounds(page, start, end, _rects);
            // Under the text, which reads through it; or, in a theme with a selection foreground, over it (below).
            if (selected is null) FillSelection(context, origin);
        }
        var paint = Paint();
        layout.DrawPage(context, origin, page, paint);
        if (_highlights.Count > 0)
        {
            var (pageStart, pageEnd) = PageRange(layout, index);
            DrawHighlightsOverText(context, layout, page, origin, pageStart, pageEnd, paint, 0, 0);
        }
        if (end > start && selected is { } foreground)
        {
            // The selection's rectangles again: drawing the highlights over the text used the list.
            _rects.Clear();
            layout.GetSelectionBounds(page, start, end, _rects);
            var selectionPaint = ForegroundPaint(paint, foreground);
            foreach (var rect in _rects)
            {
                var shown = rect.Offset(origin);
                using (context.PushClip(shown))
                {
                    context.FillRectangle(shown, SelectionBrush);
                    layout.DrawPage(context, origin, page, selectionPaint);
                }
            }
        }
        layout.FinishDrawing(context);
    }

    /// <summary>Fills the selection's rectangles (in <see cref="_rects"/>, from <paramref name="origin"/>) under the text.</summary>
    private void FillSelection(DrawingContext context, Point origin)
    {
        var brush = SelectionBrush;
        foreach (var rect in _rects) context.FillRectangle(rect.Offset(origin), brush);
    }

    /// <summary>
    /// Draws the part of the column from <paramref name="top"/> to <paramref name="bottom"/> (in the column's
    /// coordinates, where the flow starts below the top margin), the highlights and the selection under its text.
    /// </summary>
    private void DrawColumn(DrawingContext context, float top, float bottom)
    {
        if (_layout is not { } layout) return;
        var origin = new Point(_columnX, _pageMargins.Top);
        var flowTop = top - origin.Y;
        var flowBottom = bottom - origin.Y;
        // Only the parts of the highlights and the selection in what is drawn.
        var (first, last) = ColumnRange(layout, flowTop, flowBottom);
        if (_highlights.Count > 0) DrawHighlights(context, layout, null, origin, first, last);
        var (start, end) = SelectionRange;
        start = Math.Max(start, first);
        end = Math.Min(end, last);
        var selected = Theme.SelectionForeground;
        if (end > start)
        {
            _rects.Clear();
            layout.GetSelectionBounds(start, end, _rects);
            // Under the text, which reads through it; or, in a theme with a selection foreground, over it (below).
            if (selected is null) FillSelection(context, origin);
        }
        var paint = Paint();
        layout.Draw(context, origin, flowTop, flowBottom, paint);
        if (_highlights.Count > 0) DrawHighlightsOverText(context, layout, null, origin, first, last, paint, flowTop, flowBottom);
        if (end > start && selected is { } foreground)
        {
            // The selection's rectangles again: drawing the highlights over the text used the list.
            _rects.Clear();
            layout.GetSelectionBounds(start, end, _rects);
            var selectionPaint = ForegroundPaint(paint, foreground);
            foreach (var rect in _rects)
            {
                var shown = rect.Offset(origin);
                using (context.PushClip(shown))
                {
                    context.FillRectangle(shown, SelectionBrush);
                    layout.Draw(context, origin, MathF.Max(flowTop, rect.Top), MathF.Min(flowBottom, rect.Bottom), selectionPaint);
                }
            }
        }
        layout.FinishDrawing(context);
    }

    // ---- The pages ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The pages, in three spreads side by side: the one before the spread shown, the one shown, and the one after,
    /// so that a turn slides pages already drawn. A turn moves the spread from the far side round to the near one
    /// and draws only that.
    /// </summary>
    private sealed class PageStrip : Element
    {
        private readonly FlowDocumentReader _reader;
        // Three spreads of two pages: spread k (0 before, 1 shown, 2 after) is _views[(k + _rotation) % 3].
        private readonly PageView[][] _views = new PageView[3][];
        private int _rotation;

        public PageStrip(FlowDocumentReader reader)
        {
            _reader = reader;
            ClipToBounds = true;
            for (var s = 0; s < 3; s++)
            {
                _views[s] = [new PageView(reader), new PageView(reader)];
                foreach (var view in _views[s]) AddChild(view);
            }
        }

        private PageView[] Spread(int k) => _views[(k + _rotation) % 3];

        /// <summary>Shows spread <paramref name="index"/> and its neighbours afresh.</summary>
        public void Show(int index)
        {
            for (var k = 0; k < 3; k++) Assign(Spread(k), index + k - 1);
            InvalidateArrange();
        }

        /// <summary>Turns one spread on or back to <paramref name="index"/>: the spread beside the shown one becomes it.</summary>
        public void Turn(int direction, int index)
        {
            _rotation = (_rotation + (direction > 0 ? 1 : 2)) % 3;
            // The spread that came round to the far side shows the next one beyond.
            Assign(Spread(direction > 0 ? 2 : 0), index + direction);
        }

        private void Assign(PageView[] spread, int index)
        {
            var per = _reader._pagesPerSpread;
            for (var i = 0; i < spread.Length; i++) spread[i].PageIndex = i < per && index >= 0 ? (index * per) + i : -1;
        }

        /// <summary>Has the views draw again whose page <paramref name="before"/> and <paramref name="after"/> mark differently.</summary>
        public void HighlightsChanged(FlowDocumentLayout layout, IReadOnlyList<TextHighlight> before, IReadOnlyList<TextHighlight> after)
        {
            foreach (var spread in _views)
            {
                foreach (var view in spread)
                {
                    if (view.PageIndex < 0 || view.PageIndex >= layout.Pages.Length) continue;
                    var (start, end) = PageRange(layout, view.PageIndex);
                    if (!SameHighlights(before, after, start, end)) view.InvalidateVisual();
                }
            }
        }

        public void InvalidatePages()
        {
            foreach (var spread in _views)
            {
                foreach (var view in spread) view.InvalidateVisual();
            }
        }

        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected override void ArrangeOverride(Rect content)
        {
            var width = content.Width;
            var per = _reader._pagesPerSpread;
            var pageWidth = _reader._pageWidth;
            for (var k = 0; k < 3; k++)
            {
                var spread = Spread(k);
                // The spreads before and after the one shown stand on either side of it, the next where pages run to.
                var x = content.X + ((k - 1) * _reader.Flow * width) + _reader._slide;
                for (var i = 0; i < spread.Length; i++)
                {
                    // Spreads were made two pages wide: with one page to a spread, the second waits unseen.
                    if (i < per) spread[i].Arrange(new Rect(x + (_reader.Slot(i) * pageWidth), content.Y, pageWidth, content.Height));
                    else spread[i].Arrange(new Rect(x + width, content.Y, 0, 0));
                }
            }
        }

        /// <summary>
        /// The page view shown at <paramref name="point"/> (in the strip), with the point in it: of two, the right one
        /// from where it starts on (beyond the strip too), else the left one.
        /// </summary>
        public (PageView View, Point Local) PageAt(Point point)
        {
            var spread = Spread(1);
            var best = spread[0];
            if (_reader._pagesPerSpread == 2)
            {
                var (left, right) = _reader.Flow > 0 ? (spread[0], spread[1]) : (spread[1], spread[0]);
                best = point.X >= right.Bounds.X ? right : left;
            }
            return (best, new Point(point.X - best.Bounds.X, point.Y - best.Bounds.Y));
        }

        /// <summary>The view showing page <paramref name="index"/> in the spreads made, or null.</summary>
        public PageView? ViewOf(int index)
        {
            foreach (var spread in _views)
            {
                foreach (var view in spread)
                {
                    if (view.PageIndex == index) return view;
                }
            }
            return null;
        }
    }

    /// <summary>One page: its own element, so it is drawn once and kept while it slides, and out of view isn't drawn.</summary>
    private sealed class PageView : Element
    {
        private readonly FlowDocumentReader _reader;
        private int _pageIndex = -1;

        public PageView(FlowDocumentReader reader)
        {
            _reader = reader;
            ClipToBounds = true;
        }

        /// <summary>The page shown; -1 for none.</summary>
        public int PageIndex
        {
            get => _pageIndex;
            set
            {
                if (_pageIndex == value) return;
                _pageIndex = value;
                InvalidateVisual();
            }
        }

        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected override void OnRender(DrawingContext context) => _reader.DrawPage(context, _pageIndex);

        protected internal override bool HitTestCore(Point point) => false;
    }

    // ---- The scrolled column -----------------------------------------------------------------------------------

    /// <summary>Scrolls the document as one column, its margins scrolling with it.</summary>
    private sealed class ColumnScroller : Scroller
    {
        private readonly FlowDocumentReader _reader;
        private readonly ColumnView _column;

        public ColumnScroller(FlowDocumentReader reader)
        {
            _reader = reader;
            _column = new ColumnView(reader, this);
            AddContent(_column);
        }

        private float ContentHeight =>
            _reader._layout is { } layout ? _reader._pageMargins.Top + layout.Height + _reader._pageMargins.Bottom : 0;

        /// <summary>The document, its width or its margins changed: what scrolls is measured again.</summary>
        public void ContentChanged() => InvalidateContentMeasure();

        public void InvalidateColumn() => _column.InvalidateVisual();

        /// <summary>The part of the column its last drawing covers, in the column's coordinates; empty before it is drawn.</summary>
        public (float Top, float Bottom) DrawnRange => _column.DrawnRange;

        protected override Size MeasureContent(Size available) => new(float.IsFinite(available.Width) ? available.Width : 0, ContentHeight);

        protected override Size ArrangeContent(Size size)
        {
            var height = MathF.Max(ContentHeight, size.Height);
            _column.Arrange(new Rect(0, 0, size.Width, height));
            // A taller view may show more than was drawn.
            _column.Scrolled(Offset.Y, size.Height);
            return new Size(size.Width, height);
        }

        protected override void OnOffsetChanged()
        {
            base.OnOffsetChanged();
            _column.Scrolled(Offset.Y, ViewportSize.Height);
            _reader.OnColumnScrolled(Offset.Y);
        }

        /// <summary>
        /// A finger pans the column up and down even where it fits the view, as the wheel scrolls it: pulled on at an
        /// end, it goes past it (<see cref="FlowDocumentReader.TurnedPast"/>).
        /// </summary>
        protected internal override bool TakesTouchPan(Orientation axis) => axis == Orientation.Vertical;

        /// <summary>Scrolls, then lets the reader see whether that went on past an end (which stops an event here from bubbling to it).</summary>
        protected internal override void OnScroll(ScrollEventArgs e)
        {
            if (e.Handled) return;
            base.OnScroll(e);
            _reader.ScrollPast(e, moved: e.Handled);
        }

        // The reader is the node assistive technology reads; it pages itself.
        protected internal override AccessibilityRole? DefaultAccessibilityRole => null;

        protected internal override AccessibilityActions DefaultAccessibilityActions => AccessibilityActions.None;
    }

    /// <summary>The column of text: draws the lines in view and a view's height around them, again once scrolling leaves those.</summary>
    private sealed class ColumnView(FlowDocumentReader reader, ColumnScroller scroller) : Element
    {
        private float _drawnTop;
        private float _drawnBottom;

        public (float Top, float Bottom) DrawnRange => (_drawnTop, _drawnBottom);

        public void Scrolled(float top, float height)
        {
            if (top < _drawnTop || top + height > _drawnBottom) InvalidateVisual();
        }

        protected override Size MeasureOverride(Size available) => Size.Zero;

        protected override void OnRender(DrawingContext context)
        {
            var top = scroller.Offset.Y;
            var height = MathF.Max(scroller.ViewportSize.Height, 1);
            _drawnTop = MathF.Max(0, top - height);
            _drawnBottom = top + (2 * height);
            reader.DrawColumn(context, _drawnTop, _drawnBottom);
        }

        protected internal override bool HitTestCore(Point point) => false;
    }

    /// <summary>
    /// The column scrolled: by the user (a gesture, the wheel, the thumb, a key), or by the reader laying it out, which
    /// keeps the position where it was.
    /// </summary>
    private void OnColumnScrolled(float top)
    {
        _geometryChanged = true;
        if (_arranging || _layout is not { } layout) return;
        // The line at the top is where the reader is now.
        var position = layout.GetLineRange(layout.GetLineAt(top)).Start;
        if (position == _position) return;
        _position = position;
        PositionChanged?.Invoke(_position);
    }

    internal override void AddDetails(ElementDetails details)
    {
        details.Add("Mode", Mode.ToString());
        details.Add("Spread", Spread.ToString());
        details.Add("PageProgression", PageProgression.ToString());
        details.Add("Position", ElementDetails.Number(Position));
        details.Add("Page", $"{ElementDetails.Number(_page.Peek() + 1)} of {ElementDetails.Number(_pageCount.Peek())}");
    }
}
