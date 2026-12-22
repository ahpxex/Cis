using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

public partial class TextBox
{
    // A press selecting by drag: which pointer, by what unit (1 a grapheme, 2 a word, 3 a paragraph), and the unit
    // first selected, which a drag by words or paragraphs keeps selected.
    private bool _selecting;
    private long _pointerId;
    private int _clickUnit;
    private int _unitStart;
    private int _unitEnd;
    private bool _commandUsed;

    // ---- Changes ---------------------------------------------------------------------------------------------------

    /// <summary>After the text changed: lays out, shows and reports it, and tells the platform what it didn't do itself.</summary>
    private void TextEdited(TextInputChanges told, bool byApp = false)
    {
        _goalX = null;
        // Wrapped text's height follows its words; a single line's follows its fonts (a script whose fallback font is
        // taller) and the line breaks a program's text keeps. Measured again only when that changed, not at every key.
        if (Wraps || (Prepare() is { } layout && layout.Height != _measuredTextHeight)) InvalidateMeasure();
        _revealCaret = true;
        RestartBlink();
        NotifyTextInputChanged(told);
        NotifyAccessibilityChanged(AccessibilityChanges.Value | AccessibilityChanges.Selection);
        SpellingTextEdited(byUser: !byApp);
        var text = _buffer.Text;
        _textSignal?.Set(text);
        TextChanged?.Invoke(text);
    }

    /// <summary>After the selection moved without the text changing.</summary>
    private void SelectionMoved(TextInputChanges told)
    {
        SpellingSelectionMoved();
        _revealCaret = true;
        RestartBlink();
        NotifyTextInputChanged(told);
        NotifyAccessibilityChanged(AccessibilityChanges.Selection);
    }

    /// <summary>
    /// Ends a composition the app interrupts, keeping its text; returns what to tell text input. The caret moves to the
    /// composition's end, which assistive technology hears of here: not every caller goes on to change the selection.
    /// </summary>
    private TextInputChanges EndComposition()
    {
        if (_buffer.Composition is null) return TextInputChanges.None;
        _buffer.FinishComposition();
        InvalidateVisual();
        NotifyAccessibilityChanged(AccessibilityChanges.Selection);
        return TextInputChanges.CompositionEnded | TextInputChanges.Selection;
    }

    private static TextInputChanges Told(bool compositionEnded) =>
        compositionEnded ? TextInputChanges.CompositionEnded : TextInputChanges.None;

    /// <summary>An edit the box makes itself (a command, a paste): the platform hears of it.</summary>
    private void Edit(TextRange range, string text, EditKind kind)
    {
        var composing = _buffer.Composition is not null;
        _buffer.Replace(range, text, kind);
        TextEdited(Told(composing) | TextInputChanges.Text | TextInputChanges.Selection);
    }

    // ---- Commands --------------------------------------------------------------------------------------------------

    /// <summary>Carries out an editing command; returns whether it was used (see <see cref="ITextInputClient.OnCommand"/>).</summary>
    private bool Execute(TextInputCommand command)
    {
        if (ViewLayout() is not { } layout) return false;
        if (command.IsMovement) return Move(command, layout);
        var editable = !_isReadOnly;
        switch (command.Kind)
        {
            case TextCommandKind.DeleteBackward:
            case TextCommandKind.DeleteForward:
            case TextCommandKind.DeleteWordBackward:
            case TextCommandKind.DeleteWordForward:
            case TextCommandKind.DeleteToLineStart:
            case TextCommandKind.DeleteToLineEnd:
            case TextCommandKind.DeleteToParagraphEnd:
                return editable && Delete(command.Kind, layout);
            case TextCommandKind.InsertNewline when !_isMultiline:
                if (Submitted is null) return false;
                Submitted();
                return true;
            case TextCommandKind.InsertNewline:
            case TextCommandKind.InsertLineBreak:
                if (!editable || !_isMultiline) return false;
                Edit(_buffer.Selection, "\n", EditKind.Typing);
                return true;
            case TextCommandKind.InsertTab:
                if (!editable || !_isMultiline) return false;
                Edit(_buffer.Selection, "\t", EditKind.Typing);
                return true;
            case TextCommandKind.Transpose:
                return editable && Transpose(layout);
            case TextCommandKind.SelectAll:
                SelectAll();
                PublishSelection();
                return true;
            case TextCommandKind.Copy:
                return Copy();
            case TextCommandKind.Cut:
                if (!editable || !Copy()) return false;
                Edit(_buffer.Selection, "", EditKind.Other);
                return true;
            case TextCommandKind.Paste:
                if (!editable) return false;
                Paste(Window?.Clipboard);
                return true;
            case TextCommandKind.Undo:
            case TextCommandKind.Redo:
                if (!editable) return false;
                var composing = _buffer.Composition is not null;
                if (command.Kind == TextCommandKind.Undo ? _buffer.Undo() : _buffer.Redo())
                {
                    TextEdited(Told(composing) | TextInputChanges.Text | TextInputChanges.Selection);
                }
                return true;
            case TextCommandKind.Cancel:
                if (Canceled is null) return false;
                Canceled();
                return true;
            default:
                // Backtab means nothing here: it goes on to the system.
                return false;
        }
    }

    /// <summary>Moves the caret, or with <see cref="TextInputCommand.Extend"/> the selection's moving end. Always used.</summary>
    private bool Move(TextInputCommand command, TextLayout layout)
    {
        var told = EndComposition();
        var selection = _buffer.Selection;
        // Moving without extending from a selection starts from the end of it the movement goes toward.
        var collapse = !command.Extend && !selection.IsEmpty;
        var active = ToShown(_buffer.Active);
        var rightToLeft = layout.Lines[layout.GetLineIndex(active)].IsRightToLeft;
        var keepGoal = false;
        TextPosition target;
        switch (command.Kind)
        {
            case TextCommandKind.MoveLeft:
            case TextCommandKind.MoveRight:
                var right = command.Kind == TextCommandKind.MoveRight;
                target = collapse
                    ? new TextPosition(ToShown(right != rightToLeft ? selection.End : selection.Start))
                    : layout.MoveVisually(active, right);
                break;
            case TextCommandKind.MoveBackward:
                target = new TextPosition(collapse ? ToShown(selection.Start) : layout.GetPreviousGraphemeBoundary(active.Offset));
                break;
            case TextCommandKind.MoveForward:
                target = new TextPosition(collapse ? ToShown(selection.End) : layout.GetNextGraphemeBoundary(active.Offset));
                break;
            case TextCommandKind.MoveUp:
            case TextCommandKind.MoveDown:
            case TextCommandKind.MovePageUp:
            case TextCommandKind.MovePageDown:
                var down = command.Kind is TextCommandKind.MoveDown or TextCommandKind.MovePageDown;
                var from = collapse ? new TextPosition(ToShown(down ? selection.End : selection.Start)) : active;
                var page = command.Kind is TextCommandKind.MovePageUp or TextCommandKind.MovePageDown;
                target = Vertical(layout, from, down, page);
                keepGoal = true;
                break;
            case TextCommandKind.MoveWordLeft:
            case TextCommandKind.MoveWordRight:
                var forward = (command.Kind == TextCommandKind.MoveWordRight) != rightToLeft;
                target = new TextPosition(forward ? layout.GetNextWordEnd(active.Offset) : layout.GetPreviousWordStart(active.Offset));
                break;
            case TextCommandKind.MoveWordBackward:
                target = new TextPosition(layout.GetPreviousWordStart(active.Offset));
                break;
            case TextCommandKind.MoveWordForward:
                target = new TextPosition(layout.GetNextWordEnd(active.Offset));
                break;
            case TextCommandKind.MoveLineLeft:
                target = layout.GetLineLeft(layout.GetLineIndex(active));
                break;
            case TextCommandKind.MoveLineRight:
                target = layout.GetLineRight(layout.GetLineIndex(active));
                break;
            case TextCommandKind.MoveLineStart:
                target = layout.GetLineStart(layout.GetLineIndex(active));
                break;
            case TextCommandKind.MoveLineEnd:
                target = layout.GetLineEnd(layout.GetLineIndex(active));
                break;
            case TextCommandKind.MoveParagraphStart:
                target = new TextPosition(ToShown(ParagraphStart(FromShown(active.Offset))));
                break;
            case TextCommandKind.MoveParagraphEnd:
                target = new TextPosition(ToShown(ParagraphEnd(FromShown(active.Offset))), CaretAffinity.Upstream);
                break;
            case TextCommandKind.MoveDocumentStart:
                target = new TextPosition(0);
                break;
            default:
                target = new TextPosition(layout.Text.Length, CaretAffinity.Upstream);
                break;
        }
        var moved = FromShown(target);
        _buffer.Select(command.Extend ? _buffer.Anchor : moved.Offset, moved);
        if (!keepGoal) _goalX = null;
        SelectionMoved(told | TextInputChanges.Selection);
        if (command.Extend) PublishSelection();
        return true;
    }

    /// <summary>
    /// The position a line or a page up or down, keeping the x the caret had when it began moving up or down. Past the
    /// first or last line, the text's start or end.
    /// </summary>
    private TextPosition Vertical(TextLayout layout, TextPosition from, bool down, bool page)
    {
        var lineIndex = layout.GetLineIndex(from);
        var x = _goalX ??= layout.GetCaretBounds(from).X;
        var lines = layout.Lines;
        if (!page)
        {
            var target = lineIndex + (down ? 1 : -1);
            if (target < 0) return new TextPosition(0);
            if (target >= lines.Length) return new TextPosition(layout.Text.Length, CaretAffinity.Upstream);
            return layout.HitTestLine(target, x);
        }
        // A page is what the window shows, less a line to keep for context.
        var line = lines[lineIndex];
        var height = MathF.Max(line.Height, (Window?.ContentArea.Height ?? 0) - line.Height);
        var y = line.Top + line.Height / 2 + (down ? height : -height);
        if (y < 0) return new TextPosition(0);
        if (y >= layout.Height) return new TextPosition(layout.Text.Length, CaretAffinity.Upstream);
        return layout.HitTest(new Point(x, y));
    }

    private bool Delete(TextCommandKind kind, TextLayout layout)
    {
        var told = EndComposition();
        var selection = _buffer.Selection;
        if (!selection.IsEmpty)
        {
            Edit(selection, "", kind == TextCommandKind.DeleteForward ? EditKind.DeleteForward : EditKind.DeleteBackward);
            return true;
        }
        var active = ToShown(_buffer.Active);
        var caret = active.Offset;
        var (start, end, editKind) = kind switch
        {
            TextCommandKind.DeleteBackward => (layout.GetPreviousGraphemeBoundary(caret), caret, EditKind.DeleteBackward),
            TextCommandKind.DeleteForward => (caret, layout.GetNextGraphemeBoundary(caret), EditKind.DeleteForward),
            TextCommandKind.DeleteWordBackward => (layout.GetPreviousWordStart(caret), caret, EditKind.Other),
            TextCommandKind.DeleteWordForward => (caret, layout.GetNextWordEnd(caret), EditKind.Other),
            TextCommandKind.DeleteToLineStart => (layout.GetLineStart(layout.GetLineIndex(active)).Offset, caret, EditKind.Other),
            TextCommandKind.DeleteToLineEnd => (caret, layout.GetLineEnd(layout.GetLineIndex(active)).Offset, EditKind.Other),
            _ => (caret, ToShown(ParagraphEnd(FromShown(caret))), EditKind.Other),
        };
        // At a line's or paragraph's end, deleting to it takes the line break.
        if (start == end && kind is TextCommandKind.DeleteToLineEnd or TextCommandKind.DeleteToParagraphEnd)
        {
            end = layout.GetNextGraphemeBoundary(caret);
        }
        if (start == end)
        {
            NotifyTextInputChanged(told);
            return true;
        }
        Edit(new TextRange(FromShown(start), FromShown(end)), "", editKind);
        return true;
    }

    /// <summary>Swaps the graphemes on either side of the caret (the last two at the text's end).</summary>
    private bool Transpose(TextLayout layout)
    {
        if (!_buffer.Selection.IsEmpty) return false;
        var length = layout.Text.Length;
        var caret = ToShown(_buffer.Active.Offset);
        var middle = caret == length ? layout.GetPreviousGraphemeBoundary(caret) : caret;
        if (middle == 0) return true;
        var start = layout.GetPreviousGraphemeBoundary(middle);
        var end = layout.GetNextGraphemeBoundary(middle);
        var (from, mid, to) = (FromShown(start), FromShown(middle), FromShown(end));
        var swapped = _buffer.GetText(new TextRange(mid, to)) + _buffer.GetText(new TextRange(from, mid));
        Edit(new TextRange(from, to), swapped, EditKind.Other);
        return true;
    }

    private static bool IsParagraphSeparator(char c) => c is '\n' or '\r' or '\v' or '\f' or '\u0085' or '\u2029';

    private int ParagraphStart(int offset)
    {
        var text = _buffer.Text;
        while (offset > 0 && !IsParagraphSeparator(text[offset - 1])) offset--;
        return offset;
    }

    private int ParagraphEnd(int offset)
    {
        var text = _buffer.Text;
        while (offset < text.Length && !IsParagraphSeparator(text[offset])) offset++;
        return offset;
    }

    // ---- The clipboard ---------------------------------------------------------------------------------------------

    /// <summary>Copies the selection; a password box never gives its text away.</summary>
    private bool Copy()
    {
        var selection = _buffer.Selection;
        if (_isPassword || selection.IsEmpty || Window?.Clipboard is not { } clipboard) return false;
        clipboard.SetText(_buffer.GetText(selection));
        return true;
    }

    /// <summary>Pastes the text of <paramref name="clipboard"/> (the clipboard, or the primary selection) over the selection.</summary>
    private void Paste(IClipboard? clipboard)
    {
        if (clipboard is null) return;
        var read = clipboard.GetTextAsync();
        if (read.IsCompletedSuccessfully) InsertPasted(read.Result);
        else PasteWhenRead(read);
    }

    /// <summary>
    /// Pastes text a clipboard reads from another process (as on Wayland and X11), if the box can still take it then.
    /// </summary>
    private async void PasteWhenRead(Task<string?> read)
    {
        string? text;
        try
        {
            text = await read.ConfigureAwait(true);
        }
        catch (Exception)
        {
            // The clipboard couldn't be read: there is nothing to paste, as when it holds no text.
            return;
        }
        if (!IsFocused || _isReadOnly || !IsEffectivelyEnabled) return;
        Reactive.Reactive.Batch((this, text), static state => state.Item1.InsertPasted(state.text));
    }

    private void InsertPasted(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!_isMultiline) text = TextInputOptions.ToSingleLine(text);
        Edit(_buffer.Composition ?? _buffer.Selection, text, EditKind.Other);
    }

    // ---- The primary selection -------------------------------------------------------------------------------------

    /// <summary>
    /// The user selected (by dragging or clicking with the pointer, extending with the keyboard, or Select All): the
    /// selection's text becomes the primary selection, where the platform has one (<see cref="Window.PrimarySelection"/>),
    /// as GTK's and Qt's text boxes do. A password's never does; an empty selection, or one being composed, leaves it as
    /// it is (another app's, or what was selected last).
    /// </summary>
    private void PublishSelection()
    {
        var selection = _buffer.Selection;
        if (_isPassword || selection.IsEmpty || _buffer.Composition is not null || Window?.PrimarySelection is not { } primary) return;
        primary.SetText(_buffer.GetText(selection));
    }

    /// <summary>
    /// A press of the middle button pastes the primary selection where it is pressed, as on Linux desktops (GTK's
    /// way): the box takes the keyboard, the caret goes to the press (a press inside the selection keeps it, which the
    /// paste replaces), and the text goes in once read. Not in a read-only box or a password's, nor where the platform
    /// has no primary selection or the user turned this off (<see cref="InputSettings.PastesPrimarySelection"/>): there
    /// the press is left to others, as before.
    /// </summary>
    private bool PastePrimaryAt(PointerEventArgs e)
    {
        if (_isReadOnly || _isPassword || !IsEffectivelyEnabled) return false;
        if (Window is not { PrimarySelection: { } primary, InputSettingsNow.PastesPrimarySelection: true } || ViewLayout() is not { } layout) return false;
        if (!IsFocused) _ = Focus();
        var told = EndComposition();
        var hit = Hit(layout, e);
        var selection = _buffer.Selection;
        if (selection.IsEmpty || hit.Offset < selection.Start || hit.Offset > selection.End) _buffer.Select(hit.Offset, hit);
        _goalX = null;
        SelectionMoved(told | TextInputChanges.Selection);
        Paste(primary);
        return true;
    }

    // ---- The pointer -----------------------------------------------------------------------------------------------

    protected internal override void OnPointerDown(PointerEventArgs e)
    {
        base.OnPointerDown(e);
        // A secondary press shows a menu (the box's own, or one around it), which it leaves unhandled for.
        if (!e.Handled && e.ChangedButton == PointerButtons.Secondary && !_selecting) PreparePressedMenu(e);
        if (!e.Handled && e.ChangedButton == PointerButtons.Middle && !_selecting && PastePrimaryAt(e))
        {
            e.Handled = true;
            return;
        }
        if (e.Handled || e.ChangedButton != PointerButtons.Primary || _selecting || ViewLayout() is not { } layout) return;
        e.Capture(this);
        _selecting = true;
        _pointerId = e.PointerId;
        var told = EndComposition();
        var hit = Hit(layout, e);
        // Presses past a triple click keep selecting paragraphs.
        _clickUnit = Math.Clamp(e.ClickCount, 1, 3);
        if (_clickUnit == 1)
        {
            var shift = (e.Modifiers & KeyModifiers.Shift) != 0;
            _buffer.Select(shift ? _buffer.Anchor : hit.Offset, hit);
        }
        else
        {
            (_unitStart, _unitEnd) = UnitAt(layout, hit);
            _buffer.Select(_unitStart, new TextPosition(_unitEnd, CaretAffinity.Upstream));
        }
        _goalX = null;
        SelectionMoved(told | TextInputChanges.Selection);
        e.Handled = true;
    }

    protected internal override void OnPointerMove(PointerEventArgs e)
    {
        base.OnPointerMove(e);
        if (!_selecting || e.PointerId != _pointerId || ViewLayout() is not { } layout) return;
        var hit = Hit(layout, e);
        if (_clickUnit == 1)
        {
            _buffer.Select(_buffer.Anchor, hit);
        }
        else
        {
            // By whole units, keeping the first one selected: from its end back to the unit under the pointer, or
            // from its start on to it.
            var (start, end) = UnitAt(layout, hit);
            if (start < _unitStart) _buffer.Select(_unitEnd, new TextPosition(start));
            else _buffer.Select(_unitStart, new TextPosition(Math.Max(end, _unitEnd), CaretAffinity.Upstream));
        }
        SelectionMoved(TextInputChanges.Selection);
        e.Handled = true;
    }

    protected internal override void OnPointerUp(PointerEventArgs e)
    {
        base.OnPointerUp(e);
        if (!_selecting || e.PointerId != _pointerId || e.ChangedButton != PointerButtons.Primary) return;
        _selecting = false;
        // What the press and its drag selected, once it is done (not at every move).
        PublishSelection();
        e.Handled = true;
    }

    protected internal override void OnPointerCancel(PointerEventArgs e)
    {
        base.OnPointerCancel(e);
        if (e.PointerId == _pointerId) _selecting = false;
    }

    /// <summary>The position in the text under the pointer.</summary>
    private TextPosition Hit(TextLayout layout, PointerEventArgs e)
    {
        var point = e.GetPosition(this);
        var origin = Origin(layout);
        return FromShown(layout.HitTest(new Point(point.X - origin.X, point.Y - origin.Y)));
    }

    /// <summary>The word (double click) or paragraph (triple click) at <paramref name="position"/>, in the text.</summary>
    private (int Start, int End) UnitAt(TextLayout layout, TextPosition position)
    {
        // A password's words aren't shown: it is one.
        if (_clickUnit == 3 || _isPassword)
        {
            return _clickUnit == 3 ? (ParagraphStart(position.Offset), ParagraphEnd(position.Offset)) : (0, _buffer.Length);
        }
        var (start, end) = layout.GetWordRange(ToShown(position));
        return (FromShown(start), FromShown(end));
    }

    // ---- The platform's text input ---------------------------------------------------------------------------------

    /// <summary>
    /// The box as the platform's text input sees it. Its calls arrive outside the window's input handling, so each
    /// runs in a reactive batch: what it changes is seen once it is done.
    /// </summary>
    private sealed class Client(TextBox box) : ITextInputClient
    {
        public int Length => box._buffer.Length;

        public TextRange Selection => box._buffer.Selection;

        public TextRange? Composition => box._buffer.Composition;

        /// <summary>The text; a password box gives bullets of the same length instead.</summary>
        public string GetText(TextRange range)
        {
            var text = box._buffer.GetText(range);
            return box._isPassword ? new string(Bullet, text.Length) : text;
        }

        public void SetSelection(TextRange selection) =>
            Reactive.Reactive.Batch((box, selection), static state => state.box.SelectFromInput(state.selection));

        public void CommitText(string text, TextRange? replace = null)
        {
            ArgumentNullException.ThrowIfNull(text);
            box._inputEdits++;
            try
            {
                Reactive.Reactive.Batch((box, text, replace), static state => state.box.CommitFromInput(state.text, state.replace));
            }
            finally
            {
                box._inputEdits--;
            }
        }

        public void SetComposition(string text, TextRange selection, TextRange? replace = null)
        {
            ArgumentNullException.ThrowIfNull(text);
            box._inputEdits++;
            try
            {
                Reactive.Reactive.Batch((box, text, selection, replace),
                    static state => state.box.ComposeFromInput(state.text, state.selection, state.replace));
            }
            finally
            {
                box._inputEdits--;
            }
        }

        public void FinishComposition() => Reactive.Reactive.Batch(box, static box => box.FinishFromInput());

        public bool OnCommand(TextInputCommand command)
        {
            Reactive.Reactive.Batch((box, command), static state => state.box._commandUsed = state.box.Execute(state.command));
            return box._commandUsed;
        }

        public Rect GetBounds(TextRange range) => box.BoundsInView(range, whole: false);

        public Rect GetUnionBounds(TextRange range) => box.BoundsInView(range, whole: true);

        public Rect VisibleBounds => box.VisibleInWindow(box.TextClip.Offset(box.BoundsInWindow.Position));

        public int? GetOffsetAt(Point point) => box.OffsetInView(point);
    }

    private void SelectFromInput(TextRange selection)
    {
        if (selection.End > _buffer.Length) throw new ArgumentOutOfRangeException(nameof(selection), $"{selection} lies outside the text of {_buffer.Length}.");
        _buffer.Select(selection.Start, new TextPosition(selection.End));
        _goalX = null;
        SelectionMoved(TextInputChanges.None);
    }

    private void CommitFromInput(string text, TextRange? replace)
    {
        // Text input sends a read-only box no text (see TextInputOptions.IsReadOnly).
        if (_isReadOnly) return;
        if (!_isMultiline) text = TextInputOptions.ToSingleLine(text);
        if (_buffer.Composition is { } composition && (replace is null || replace == composition))
        {
            // The composition becomes what was committed: one typing edit from what it replaced.
            _buffer.SetComposition(composition, text, TextRange.Caret(text.Length));
            _buffer.FinishComposition();
        }
        else
        {
            _buffer.Replace(replace ?? _buffer.Selection, text, EditKind.Typing);
        }
        TextEdited(TextInputChanges.None);
    }

    /// <summary>Sets the text the app set while text input's edit was being applied (see <see cref="Text"/>).</summary>
    private void ApplyTextAfterInput()
    {
        if (_textAfterInput is not { } text) return;
        _textAfterInput = null;
        Text = text;
    }

    private void ComposeFromInput(string text, TextRange selection, TextRange? replace)
    {
        if (_isReadOnly) return;
        if (!_isMultiline) text = TextInputOptions.ToSingleLine(text);
        _buffer.SetComposition(replace ?? _buffer.Composition ?? _buffer.Selection, text, selection);
        TextEdited(TextInputChanges.None);
    }

    private void FinishFromInput()
    {
        if (_buffer.Composition is null) return;
        _buffer.FinishComposition();
        SelectionMoved(TextInputChanges.None);
    }

    /// <summary>
    /// Where <paramref name="range"/> is drawn in the view: its first line's part, or all of it when
    /// <paramref name="whole"/>; the caret for an empty range.
    /// </summary>
    private Rect BoundsInView(TextRange range, bool whole)
    {
        var bounds = BoundsInWindow;
        if (ViewLayout() is not { } layout) return new Rect(bounds.X, bounds.Y, 0, bounds.Height);
        var start = Math.Clamp(range.Start, 0, _buffer.Length);
        var end = Math.Clamp(range.End, start, _buffer.Length);
        var origin = Origin(layout);
        var at = new Point(origin.X + bounds.X, origin.Y + bounds.Y);
        if (start == end)
        {
            // The caret sticks where the box's caret does, if it is there.
            var affinity = _buffer.Active.Offset == start ? _buffer.Active.Affinity : CaretAffinity.Downstream;
            return layout.GetCaretBounds(ToShown(new TextPosition(start, affinity))).Offset(at);
        }
        _rects.Clear();
        layout.GetSelectionBounds(ToShown(start), ToShown(end), _rects);
        if (_rects.Count == 0) return layout.GetCaretBounds(new TextPosition(ToShown(start))).Offset(at);
        var first = _rects[0];
        var union = first;
        foreach (var rect in _rects)
        {
            if (whole || rect.Y == first.Y) union = union.Union(rect);
        }
        return union.Offset(at);
    }

    private int? OffsetInView(Point point)
    {
        var bounds = BoundsInWindow;
        if (!bounds.Contains(point) || ViewLayout() is not { } layout) return null;
        var origin = Origin(layout);
        return FromShown(layout.HitTest(new Point(point.X - bounds.X - origin.X, point.Y - bounds.Y - origin.Y)).Offset);
    }
}
