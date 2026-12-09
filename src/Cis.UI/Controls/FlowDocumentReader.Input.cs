using System.Text;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

public sealed partial class FlowDocumentReader
{
    private readonly Client _client;

    // The selection: where it was started, and its end that moves.
    private int _selectionAnchor;
    private int _selectionActive;
    // A press selecting by drag: which pointer, by what unit (1 a character, 2 a word, 3 a paragraph), and the unit
    // first selected, which a drag by words or paragraphs keeps selected.
    private bool _selecting;
    private long _pointerId;
    private int _clickUnit;
    private int _unitStart;
    private int _unitEnd;
    // A swipe turning pages: whether one is under way, along which axis, and how far it went toward the end.
    private bool _dragging;
    private bool _swipeVertical;
    private float _swipe;
    // Wheel lines not yet turned into a page.
    private float _wheel;
    // Scrolling on at an end of the column: whether it may go past it (a swipe that began there, or the wheel turned
    // again after resting there), how far it went (toward the end: positive past the bottom, negative past the top),
    // and when the wheel last turned.
    private bool _pastArmed;
    private float _past;
    private TimeSpan? _lastWheel;
    private bool _commandUsed;

    /// <summary>Raised when the selection changes, with the selection as it is now.</summary>
    public event Action<TextRange>? SelectionChanged;

    /// <summary>
    /// Raised when a press goes up without having selected anything, with the offset in the document of the character
    /// (or image) it went up on: where an app follows a link. Not raised for a click on no text (a margin, the space
    /// past a line's end).
    /// </summary>
    public event Action<int>? TextClicked;

    /// <summary>The selection, from its lower end to its higher one, in the document's text; empty when nothing is selected.</summary>
    public TextRange Selection
    {
        get
        {
            var (start, end) = SelectionRange;
            return new TextRange(start, end);
        }
    }

    /// <summary>The selected text as it reads: without the placeholders of images, a line break where a line is broken within a block.</summary>
    public string SelectedText
    {
        get
        {
            var (start, end) = SelectionRange;
            return _layout is null || end <= start ? "" : Readable(_layout.Document.Text, start, end);
        }
    }

    private (int Start, int End) SelectionRange => (Math.Min(_selectionAnchor, _selectionActive), Math.Max(_selectionAnchor, _selectionActive));

    private int TextLength => _layout?.Document.Text.Length ?? 0;

    /// <summary>Selects <paramref name="range"/>, which lies within the document's text (empty to select nothing).</summary>
    public void Select(TextRange range)
    {
        if (range.End > TextLength) throw new ArgumentOutOfRangeException(nameof(range), $"{range} lies outside the text of {TextLength}.");
        SetSelection(range.Start, range.End, reveal: false);
    }

    public void SelectAll() => SetSelection(0, TextLength, reveal: false);

    private void SetSelection(int anchor, int active, bool reveal)
    {
        var length = TextLength;
        anchor = Math.Clamp(anchor, 0, length);
        active = Math.Clamp(active, 0, length);
        if (reveal) Reveal(active);
        if (anchor == _selectionAnchor && active == _selectionActive) return;
        var hadSelection = _selectionAnchor != _selectionActive;
        _selectionAnchor = anchor;
        _selectionActive = active;
        if (hadSelection || anchor != active) InvalidateDrawings();
        NotifyTextInputChanged(TextInputChanges.Selection);
        NotifyAccessibilityChanged(AccessibilityChanges.Selection);
        SelectionChanged?.Invoke(Selection);
    }

    /// <summary>Shows the page or line holding <paramref name="offset"/>, as little moved as can be.</summary>
    private void Reveal(int offset)
    {
        if (_layout is not { } layout || _restore) return;
        if (_mode == ReadingMode.Paged)
        {
            var spread = layout.PageOf(offset) / _pagesPerSpread;
            if (spread != _spreadIndex) GoToSpread(spread, animate: false);
        }
        else
        {
            var line = layout.GetLineBounds(layout.GetLineIndex(offset));
            _scroller.ScrollIntoView(new Rect(0, line.Y + _pageMargins.Top, 1, line.Height));
        }
    }

    /// <summary>Copies the selection as it reads; returns whether there was one to copy.</summary>
    private bool Copy()
    {
        var text = SelectedText;
        if (text.Length == 0 || Window?.Clipboard is not { } clipboard) return false;
        clipboard.SetText(text);
        return true;
    }

    /// <summary>The document's text from <paramref name="start"/> to <paramref name="end"/> as a reader would copy it.</summary>
    private static string Readable(string text, int start, int end)
    {
        var part = text.AsSpan(start, end - start);
        if (!part.ContainsAny('\uFFFC', '\u2028')) return part.ToString();
        var builder = new StringBuilder(part.Length);
        foreach (var c in part)
        {
            if (c == '\uFFFC') continue;
            builder.Append(c == '\u2028' ? '\n' : c);
        }
        return builder.ToString();
    }

    // ---- Focus -------------------------------------------------------------------------------------------------

    protected internal override void OnGotFocus()
    {
        base.OnGotFocus();
        // The selection shows in the focused color.
        if (_selectionAnchor != _selectionActive) InvalidateDrawings();
    }

    protected internal override void OnLostFocus()
    {
        base.OnLostFocus();
        _selecting = false;
        if (_selectionAnchor != _selectionActive) InvalidateDrawings();
    }

    // ---- Keys --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Turns pages, or scrolls: the arrows, Page Up and Down, Space (Shift+Space back), Home and End. Keys with other
    /// modifiers are left for shortcuts and the editing commands (select all, copy).
    /// </summary>
    protected internal override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _layout is null || (e.Modifiers & ~KeyModifiers.Shift) != KeyModifiers.None) return;
        var shift = (e.Modifiers & KeyModifiers.Shift) != 0;
        var used = _mode == ReadingMode.Paged ? PageKey(e.Key, shift) : ScrollKey(e.Key, shift);
        if (used) e.Handled = true;
    }

    private bool PageKey(Key key, bool shift)
    {
        switch (key)
        {
            case Key.Space:
                TurnPage(shift ? -1 : 1);
                return true;
            case Key.ArrowRight or Key.ArrowDown or Key.PageDown when !shift:
                TurnPage(1);
                return true;
            case Key.ArrowLeft or Key.ArrowUp or Key.PageUp when !shift:
                TurnPage(-1);
                return true;
            case Key.Home when !shift:
                GoToSpread(0, animate: false);
                return true;
            case Key.End when !shift:
                GoToSpread(SpreadCount() - 1, animate: false);
                return true;
            default:
                return false;
        }
    }

    private bool ScrollKey(Key key, bool shift)
    {
        var page = MathF.Max(Scroller.LineHeight, _scroller.ViewportSize.Height - (2 * Scroller.LineHeight));
        switch (key)
        {
            case Key.Space:
                ScrollPage(shift ? -1 : 1, page);
                return true;
            case Key.PageDown when !shift:
                ScrollPage(1, page);
                return true;
            case Key.PageUp when !shift:
                ScrollPage(-1, page);
                return true;
            case Key.ArrowDown when !shift:
                _scroller.ScrollBy(0, Scroller.LineHeight);
                return true;
            case Key.ArrowUp when !shift:
                _scroller.ScrollBy(0, -Scroller.LineHeight);
                return true;
            case Key.Home when !shift:
                _scroller.Offset = default;
                return true;
            case Key.End when !shift:
                _scroller.Offset = _scroller.MaxOffset;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Scrolls a view's height on or back; at the end already, goes past it.</summary>
    private bool ScrollPage(int direction, float page)
    {
        if (_scroller.ScrollBy(0, direction * page)) return true;
        TurnedPast?.Invoke(direction);
        return false;
    }

    // ---- Swipes and the wheel ------------------------------------------------------------------------------------

    /// <summary>
    /// How long the wheel rests between turns for the next turn to start afresh: the turns that scrolled the column to
    /// an end stop there, and only the wheel turned again after it rested goes past it.
    /// </summary>
    internal static readonly TimeSpan WheelRest = TimeSpan.FromMilliseconds(300);

    /// <summary>How far the wheel goes past an end of the column, once rested there, to go past it.</summary>
    internal const float WheelPastDistance = 3 * Scroller.LineHeight;

    /// <summary>How far a swipe pulls past an end of the column, as a share of the view's height, to go past it when released.</summary>
    internal const float SwipePastShare = 0.12f;

    /// <summary>
    /// On pages, a swipe drags them, and turns them if it went far enough; each line of a wheel turns one. A scrolled
    /// column scrolls itself, and what it can't take at an end goes past it (<see cref="ScrollPast"/>).
    /// </summary>
    protected internal override void OnScroll(ScrollEventArgs e)
    {
        base.OnScroll(e);
        // The column passes on what it can't take itself (ColumnScroller.OnScroll).
        if (e.Handled || _mode != ReadingMode.Paged || _layout is null) return;
        e.Handled = true;
        if (e.Unit == ScrollUnit.Line || e.Phase == GesturePhase.None)
        {
            var lines = e.Unit == ScrollUnit.Line ? e.Delta.X + e.Delta.Y : (e.Delta.X + e.Delta.Y) / Scroller.LineHeight;
            _wheel += lines;
            if (MathF.Abs(_wheel) < 1) return;
            TurnPage(Math.Sign(_wheel));
            _wheel = 0;
            return;
        }
        // The system's momentum after the fingers left: the slide after a swipe is the reader's own.
        if (e.IsMomentum) return;
        switch (e.Phase)
        {
            case GesturePhase.Began:
            case GesturePhase.Changed:
                if (!_dragging)
                {
                    _dragging = true;
                    _swipeVertical = MathF.Abs(e.Delta.Y) > MathF.Abs(e.Delta.X);
                    // Catching pages still sliding: the swipe goes on from where they are.
                    _swipe = -_slide;
                    _slideStart = null;
                }
                _swipe += _swipeVertical ? e.Delta.Y : e.Delta.X;
                // Past the first or last spread, the pages only give a little.
                var past = (_swipe > 0 && _spreadIndex >= SpreadCount() - 1) || (_swipe < 0 && _spreadIndex <= 0);
                _slide = past ? -_swipe / 3 : -_swipe;
                _strip.InvalidateArrange();
                break;
            case GesturePhase.Ended:
            case GesturePhase.Cancelled:
                if (!_dragging) return;
                _dragging = false;
                var far = _strip.Bounds.Width * 0.12f;
                var turned = e.Phase == GesturePhase.Ended && MathF.Abs(_swipe) > far && TurnPage(Math.Sign(_swipe));
                // Not turned: the pages slide back.
                if (!turned) StartSlide(_slide);
                break;
        }
    }

    /// <summary>
    /// Goes past an end of the scrolled column (<see cref="TurnedPast"/>) when the user scrolls on there deliberately,
    /// as the paged swipe does past the last page: a swipe that began at the end and pulled past it far enough before
    /// it was released, or the wheel turned on past it after resting there. Scrolling that reached the end on its way
    /// (a swipe, a spin of the wheel, the momentum after a swipe) stops there, so the next part isn't opened by
    /// accident.
    /// </summary>
    /// <remarks>
    /// The column calls this with each event it was given, once it scrolled by it or couldn't
    /// (<paramref name="moved"/>): one that didn't move it found it at the end the event scrolls toward.
    /// </remarks>
    private void ScrollPast(ScrollEventArgs e, bool moved)
    {
        if (_layout is null) return;
        var delta = e.Delta.Y * (e.Unit == ScrollUnit.Line ? Scroller.LineHeight : 1);
        if (e.Unit == ScrollUnit.Line || e.Phase == GesturePhase.None)
        {
            var rested = _lastWheel is not { } last || e.Timestamp - last >= WheelRest;
            _lastWheel = e.Timestamp;
            if (moved || delta == 0)
            {
                // Still scrolling (or across): what reached the end on the way doesn't go past it.
                ResetPast(armed: false);
                return;
            }
            if (!_pastArmed)
            {
                if (!rested) return;
                ResetPast(armed: true);
            }
            GoPast(delta, WheelPastDistance, e);
            return;
        }
        // The system's momentum after the fingers left goes no further than the column does.
        if (e.IsMomentum) return;
        switch (e.Phase)
        {
            case GesturePhase.Began:
                // At an end, a new swipe may go past it.
                ResetPast(armed: _scroller.Offset.Y <= 0 || _scroller.Offset.Y >= _scroller.MaxOffset.Y);
                if (moved) ResetPast(armed: false);
                else if (_pastArmed) _past += delta;
                break;
            case GesturePhase.Changed:
                if (moved) ResetPast(armed: false);
                else if (_pastArmed) _past += delta;
                break;
            case GesturePhase.Ended:
                var far = _scroller.ViewportSize.Height * SwipePastShare;
                var direction = Math.Sign(_past);
                var past = _pastArmed && MathF.Abs(_past) > far;
                ResetPast(armed: false);
                if (past) TurnedPast?.Invoke(direction);
                break;
            case GesturePhase.Cancelled:
                ResetPast(armed: false);
                break;
        }
        if (_pastArmed) e.Handled = true;
    }

    /// <summary>The wheel turned <paramref name="delta"/> on past an end: goes past it once that adds up to <paramref name="distance"/>.</summary>
    private void GoPast(float delta, float distance, ScrollEventArgs e)
    {
        e.Handled = true;
        // Back the other way at an end: what went toward it doesn't count anymore.
        if (_past != 0 && Math.Sign(delta) != Math.Sign(_past)) _past = 0;
        _past += delta;
        if (MathF.Abs(_past) < distance) return;
        var direction = Math.Sign(_past);
        // Once past, the wheel has to rest again to go past the next part's end too.
        ResetPast(armed: false);
        TurnedPast?.Invoke(direction);
    }

    private void ResetPast(bool armed)
    {
        _pastArmed = armed;
        _past = 0;
    }

    // ---- The pointer: selecting --------------------------------------------------------------------------------

    protected internal override bool HitTestCore(Point point) => true;

    protected internal override bool UsesPresses => true;

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _selecting || _layout is not { } layout) return;
        e.Capture(this);
        _selecting = true;
        _pointerId = e.PointerId;
        var offset = OffsetAt(e.GetPosition(this));
        // Presses past a triple click keep selecting paragraphs.
        _clickUnit = Math.Clamp(e.ClickCount, 1, 3);
        if (_clickUnit == 1)
        {
            var shift = (e.Modifiers & KeyModifiers.Shift) != 0;
            SetSelection(shift ? _selectionAnchor : offset, offset, reveal: false);
        }
        else
        {
            (_unitStart, _unitEnd) = UnitAt(layout, offset);
            SetSelection(_unitStart, _unitEnd, reveal: false);
        }
        e.Handled = true;
    }

    protected internal override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!_selecting || e.PointerId != _pointerId || _layout is not { } layout) return;
        var offset = OffsetAt(e.GetPosition(this));
        if (_clickUnit == 1)
        {
            SetSelection(_selectionAnchor, offset, reveal: false);
        }
        else
        {
            // By whole units, keeping the first one selected.
            var (start, end) = UnitAt(layout, offset);
            if (start < _unitStart) SetSelection(_unitEnd, start, reveal: false);
            else SetSelection(_unitStart, Math.Max(end, _unitEnd), reveal: false);
        }
        e.Handled = true;
    }

    protected internal override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_selecting || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
        _selecting = false;
        e.Handled = true;
        // A click: a single press that selected nothing, on text.
        if (_clickUnit == 1 && _selectionAnchor == _selectionActive && CharacterAt(e.GetPosition(this)) is >= 0 and var character)
        {
            TextClicked?.Invoke(character);
        }
    }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        base.OnPointerCancel(e);
        if (e.PointerId == _pointerId) _selecting = false;
    }

    /// <summary>The word (double click) or block (triple click) at <paramref name="offset"/>, its line feed left out.</summary>
    private (int Start, int End) UnitAt(FlowDocumentLayout layout, int offset)
    {
        if (_clickUnit == 2) return layout.GetWordRange(offset);
        var document = layout.Document;
        if (document.Blocks.IsEmpty) return (0, 0);
        var block = document.BlockAt(offset);
        return (document.BlockStart(block), document.BlockStart(block + 1) - 1);
    }

    /// <summary>The offset in the document nearest <paramref name="point"/>, in the reader.</summary>
    private int OffsetAt(Point point)
    {
        if (_layout is not { } layout) return 0;
        if (_mode == ReadingMode.Paged)
        {
            var strip = _strip.Bounds;
            var (view, local) = _strip.PageAt(new Point(point.X - strip.X, point.Y - strip.Y));
            var pages = layout.Pages;
            if (view.PageIndex < 0 || view.PageIndex >= pages.Length)
            {
                // Beside the text (the empty page facing the last): where the spread shown starts. Not the position,
                // which may have been set since the last layout to somewhere not shown yet, even past the end.
                return pages.IsEmpty ? 0 : pages[Math.Min(_spreadIndex * _pagesPerSpread, pages.Length - 1)].Start;
            }
            return layout.HitTest(pages[view.PageIndex], new Point(local.X - _columnX, local.Y - _pageMargins.Top));
        }
        var viewport = _scroller.Bounds;
        var offset = _scroller.Offset;
        return layout.HitTest(new Point(point.X - viewport.X - _columnX, point.Y - viewport.Y + offset.Y - _pageMargins.Top));
    }

    /// <summary>The offset in the document of what is drawn under <paramref name="point"/>, in the reader; -1 for nothing.</summary>
    private int CharacterAt(Point point)
    {
        if (_layout is not { } layout) return -1;
        if (_mode == ReadingMode.Paged)
        {
            var strip = _strip.Bounds;
            var (view, local) = _strip.PageAt(new Point(point.X - strip.X, point.Y - strip.Y));
            var pages = layout.Pages;
            if (view.PageIndex < 0 || view.PageIndex >= pages.Length) return -1;
            return layout.GetCharacterAt(pages[view.PageIndex], new Point(local.X - _columnX, local.Y - _pageMargins.Top));
        }
        var viewport = _scroller.Bounds;
        var offset = _scroller.Offset;
        return layout.GetCharacterAt(new Point(point.X - viewport.X - _columnX, point.Y - viewport.Y + offset.Y - _pageMargins.Top));
    }

    // ---- Where text is on the screen -----------------------------------------------------------------------------

    /// <summary>
    /// Where <paramref name="range"/> is drawn, in the window: its first line's part (or the caret, empty), or with
    /// <paramref name="whole"/> all of it. Text on pages not shown is where it would be beside the pages shown.
    /// </summary>
    private Rect BoundsInView(TextRange range, bool whole)
    {
        var window = BoundsInWindow;
        if (_layout is not { } layout) return new Rect(window.X + ContentBounds.X, window.Y + ContentBounds.Y, 0, 0);
        var start = Math.Clamp(range.Start, 0, TextLength);
        var end = Math.Clamp(range.End, start, TextLength);
        Rect? result = null;
        if (_mode == ReadingMode.Paged)
        {
            var first = layout.PageOf(start);
            // Where nothing of the range is drawn (it is empty, or only a paragraph's end): the caret, on its page.
            var caret = (layout.GetCaretBounds(layout.Pages[first], start) ?? new Rect(0, 0, 0, layout.Settings.Size)).Offset(PageOrigin(first));
            if (start == end) return caret.Offset(window.Position);
            var last = whole ? layout.PageOf(end) : first;
            for (var p = first; p <= last; p++)
            {
                _rects.Clear();
                layout.GetSelectionBounds(layout.Pages[p], start, end, _rects);
                var origin = PageOrigin(p);
                foreach (var rect in _rects)
                {
                    var placed = rect.Offset(origin);
                    if (!whole) return placed.Offset(window.Position);
                    result = result?.Union(placed) ?? placed;
                }
            }
            return (result ?? caret).Offset(window.Position);
        }
        var column = new Point(_scroller.Bounds.X + _columnX, _scroller.Bounds.Y + _pageMargins.Top - _scroller.Offset.Y);
        if (start == end) return layout.GetCaretBounds(start).Offset(column).Offset(window.Position);
        _rects.Clear();
        layout.GetSelectionBounds(start, whole ? end : Math.Min(end, layout.GetLineRange(layout.GetLineIndex(start)).End), _rects);
        foreach (var rect in _rects)
        {
            var placed = rect.Offset(column);
            if (!whole) return placed.Offset(window.Position);
            result = result?.Union(placed) ?? placed;
        }
        return (result ?? layout.GetCaretBounds(start).Offset(column)).Offset(window.Position);
    }

    /// <summary>Where the column of page <paramref name="page"/> starts in the reader, beside the pages shown if it isn't one.</summary>
    private Point PageOrigin(int page)
    {
        var strip = _strip.Bounds;
        var spread = (page / _pagesPerSpread) - _spreadIndex;
        var x = strip.X + (spread * strip.Width) + _slide + (page % _pagesPerSpread * _pageWidth) + _columnX;
        return new Point(x, strip.Y + _pageMargins.Top);
    }

    /// <summary>The offset nearest <paramref name="point"/> in the window, or null when it isn't over the reader.</summary>
    private int? OffsetInView(Point point)
    {
        var bounds = BoundsInWindow;
        if (!bounds.Contains(point) || _layout is null) return null;
        return OffsetAt(new Point(point.X - bounds.X, point.Y - bounds.Y));
    }

    // ---- The platform's text input -------------------------------------------------------------------------------

    /// <summary>Read-only text of many lines: text input sends selections and commands (select all, copy), never text.</summary>
    protected internal override ITextInputClient? TextInputClient => _client;

    protected internal override TextInputOptions TextInputOptions => new(TextInputKind.Text, IsMultiline: true, IsReadOnly: true);

    private bool Execute(TextInputCommand command)
    {
        switch (command.Kind)
        {
            case TextCommandKind.SelectAll:
                SelectAll();
                return true;
            case TextCommandKind.Copy:
                return Copy();
            case TextCommandKind.Cancel:
                if (_selectionAnchor == _selectionActive) return false;
                SetSelection(_selectionActive, _selectionActive, reveal: false);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The reader as the platform's text input sees it. Its calls arrive outside the window's input handling, so each
    /// runs in a reactive batch.
    /// </summary>
    private sealed class Client(FlowDocumentReader reader) : ITextInputClient
    {
        public int Length => reader.TextLength;

        public TextRange Selection => reader.Selection;

        public TextRange? Composition => null;

        public string GetText(TextRange range) => reader._layout?.Document.Text.Substring(range.Start, range.Length) ?? "";

        public void SetSelection(TextRange selection) =>
            Reactive.Reactive.Batch((reader, selection), static state => state.reader.SelectFromOutside(state.selection));

        // Read-only: text input sends no text and no composition.
        public void CommitText(string text, TextRange? replace = null)
        {
        }

        public void SetComposition(string text, TextRange selection, TextRange? replace = null)
        {
        }

        public void FinishComposition()
        {
        }

        public bool OnCommand(TextInputCommand command)
        {
            Reactive.Reactive.Batch((reader, command), static state => state.reader._commandUsed = state.reader.Execute(state.command));
            return reader._commandUsed;
        }

        public Rect GetBounds(TextRange range) => reader.BoundsInView(range, whole: false);

        public Rect GetUnionBounds(TextRange range) => reader.BoundsInView(range, whole: true);

        public Rect VisibleBounds => reader.VisibleInWindow(reader.BoundsInWindow);

        public int? GetOffsetAt(Point point) => reader.OffsetInView(point);
    }

    /// <summary>A selection made by text input or assistive technology: shown, turning to it if it is elsewhere.</summary>
    private void SelectFromOutside(TextRange selection)
    {
        if (selection.End > TextLength) throw new ArgumentOutOfRangeException(nameof(selection), $"{selection} lies outside the text of {TextLength}.");
        SetSelection(selection.Start, selection.End, reveal: true);
    }
}
