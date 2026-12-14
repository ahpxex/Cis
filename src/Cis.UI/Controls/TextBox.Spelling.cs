using Cis.Graphics;
using Cis.Platform;
using Cis.Text;
using Cis.Threading;

namespace Cis.UI;

public partial class TextBox
{
    /// <summary>How long typing rests before the text is checked again.</summary>
    public static readonly TimeSpan SpellingDelay = TimeSpan.FromMilliseconds(400);

    private bool? _checksSpelling;
    private string? _spellingLanguage;
    // The words marked as misspelled, in the text as it is now, in order; and the text they were marked in, which the
    // marks follow through each edit.
    private readonly List<TextRange> _misspelled = new();
    private string _markedText = "";
    // The spell checker's document for this box, from the first check while it is in a window; and the timer that
    // checks once typing rests.
    private ISpellingDocument? _spellingDocument;
    private DispatcherTimer? _spellingTimer;
    // Counts the checks asked for and the reasons to drop their answers (the text, the box, its settings changed):
    // an answer is applied only if nothing happened since it was asked for.
    private int _spellingSerial;
    // Where the caret was after the user's last edit, while it stays there: the word being typed there isn't marked
    // until the caret leaves it. -1 when the caret moved since.
    private int _typingAt = -1;
    // The window that knows the box holds marks (Window.ForgetMisspelled), while it does.
    private Window? _spellingWindow;

    /// <summary>
    /// Whether the box marks words the system's spell checker doesn't know, underlining them with red dots: by default
    /// a multi-line box does, as prose is typed there; a line (a name, a search) doesn't. Never in a password, nor in a
    /// read-only box. The text is checked while the box has focus, once typing rests (<see cref="SpellingDelay"/>), and
    /// the word being typed isn't marked until the caret leaves it.
    /// </summary>
    public bool ChecksSpelling
    {
        get => _checksSpelling ?? _isMultiline;
        set
        {
            if (_checksSpelling == value) return;
            _checksSpelling = value;
            SpellingSettingsChanged();
        }
    }

    /// <summary>
    /// The language the text is checked in, one of the spell checker's (<see cref="ISpellChecker.Languages"/>): null (the
    /// default) for the system to tell the language of the text, as it does across the user's languages.
    /// </summary>
    public string? SpellingLanguage
    {
        get => _spellingLanguage;
        set
        {
            if (value is { Length: 0 }) throw new ArgumentException("A language is named, or null for the system to tell it.", nameof(value));
            if (_spellingLanguage == value) return;
            _spellingLanguage = value;
            SpellingSettingsChanged();
        }
    }

    /// <summary>The words marked as misspelled now, as ranges of the text, in order.</summary>
    public IReadOnlyList<TextRange> Misspelled => _misspelled;

    /// <summary>Whether the box checks its text now: it is set to, the text isn't secret or read-only, and the platform has a spell checker.</summary>
    private bool SpellingApplies => ChecksSpelling && !_isPassword && !_isReadOnly && Window?.SpellChecker is not null;

    /// <summary>A setting the marks depend on changed: they are dropped, and the text checked again if it still applies.</summary>
    private void SpellingSettingsChanged()
    {
        ClearMisspelled();
        if (!SpellingApplies)
        {
            CloseSpellingDocument();
            return;
        }
        if (IsFocused) CheckSpellingSoon(TimeSpan.Zero);
    }

    private void ClearMisspelled()
    {
        _spellingSerial++;
        _spellingTimer?.Stop();
        _typingAt = -1;
        if (_misspelled.Count == 0) return;
        _misspelled.Clear();
        InvalidateVisual();
        UpdateSpellingRegistration();
    }

    /// <summary>Tells the window whether the box holds marks, so that a word learned anywhere in the app is unmarked here too.</summary>
    private void UpdateSpellingRegistration()
    {
        var window = _misspelled.Count > 0 ? Window : null;
        if (window == _spellingWindow) return;
        _spellingWindow?.MarkedTextBoxes.Remove(this);
        _spellingWindow = window;
        _ = window?.MarkedTextBoxes.Add(this);
    }

    private void CloseSpellingDocument()
    {
        _spellingDocument?.Dispose();
        _spellingDocument = null;
    }

    /// <summary>Checks the text once <paramref name="delay"/> has passed, instead of when it was due before.</summary>
    private void CheckSpellingSoon(TimeSpan delay)
    {
        if (Window is not { } window || !SpellingApplies) return;
        _spellingTimer ??= window.Dispatcher.CreateTimer(CheckSpelling);
        _spellingTimer.Start(delay);
    }

    /// <summary>Asks the spell checker for the words of the text it doesn't know; the answer replaces the marks.</summary>
    private void CheckSpelling()
    {
        if (Window is not { } window || window.SpellChecker is not { } checker || !SpellingApplies) return;
        // What an input method is composing isn't the user's text yet: checked once it is.
        if (_buffer.Composition is not null)
        {
            CheckSpellingSoon(SpellingDelay);
            return;
        }
        _spellingDocument ??= checker.OpenDocument();
        var serial = ++_spellingSerial;
        var text = _buffer.Text;
        var check = _spellingDocument.CheckAsync(text, _spellingLanguage);
        _ = window.Dispatcher.Complete(check, misspelled =>
        {
            if (serial != _spellingSerial || !ReferenceEquals(text, _buffer.Text) || !SpellingApplies) return false;
            _misspelled.Clear();
            _misspelled.AddRange(misspelled);
            _markedText = text;
            InvalidateVisual();
            UpdateSpellingRegistration();
            return true;
        });
    }

    /// <summary>
    /// After an edit: the marks follow the text, those the edit touched dropped, and the text is checked again once
    /// typing rests. An edit the app made (setting <see cref="Text"/>) drops them all.
    /// </summary>
    private void SpellingTextEdited(bool byUser)
    {
        if (!SpellingApplies)
        {
            if (_misspelled.Count > 0) ClearMisspelled();
            return;
        }
        var text = _buffer.Text;
        if (!byUser)
        {
            ClearMisspelled();
        }
        else
        {
            _spellingSerial++;
            ShiftMisspelled(_markedText, text);
            _typingAt = _buffer.Selection.IsEmpty ? _buffer.Selection.Start : -1;
        }
        _markedText = text;
        if (IsFocused) CheckSpellingSoon(SpellingDelay);
    }

    /// <summary>
    /// Moves the marks from <paramref name="before"/> to <paramref name="after"/>: the edit is what lies between the
    /// texts' common start and common end; marks before it stay, marks after it move with the text, and marks it
    /// touches go, until the next check says.
    /// </summary>
    private void ShiftMisspelled(string before, string after)
    {
        if (_misspelled.Count == 0) return;
        var shorter = Math.Min(before.Length, after.Length);
        var start = before.AsSpan(0, shorter).CommonPrefixLength(after.AsSpan(0, shorter));
        var end = 0;
        while (end < shorter - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        var removedEnd = before.Length - end;
        var delta = after.Length - before.Length;
        var kept = 0;
        for (var i = 0; i < _misspelled.Count; i++)
        {
            var mark = _misspelled[i];
            if (mark.End < start) _misspelled[kept++] = mark;
            else if (mark.Start > removedEnd) _misspelled[kept++] = new TextRange(mark.Start + delta, mark.End + delta);
        }
        if (kept == _misspelled.Count) return;
        _misspelled.RemoveRange(kept, _misspelled.Count - kept);
        InvalidateVisual();
        UpdateSpellingRegistration();
    }

    /// <summary>The caret moved without an edit: the word typed last is marked if it is misspelled.</summary>
    private void SpellingSelectionMoved()
    {
        if (_typingAt < 0) return;
        _typingAt = -1;
        if (_misspelled.Count > 0) InvalidateVisual();
    }

    /// <summary>Whether <paramref name="mark"/> is the word the caret is typing in, which isn't marked yet.</summary>
    private bool IsBeingTyped(TextRange mark) => _typingAt >= mark.Start && _typingAt <= mark.End;

    private void SpellingFocusChanged(bool focused)
    {
        if (focused) CheckSpellingSoon(TimeSpan.Zero);
        else SpellingSelectionMoved();
    }

    private void SpellingDetached()
    {
        _spellingSerial++;
        _spellingTimer?.Dispose();
        _spellingTimer = null;
        CloseSpellingDocument();
        // Out of the window: no longer one of its boxes with marks (the marks stay with the box, as its text does).
        _ = _spellingWindow?.MarkedTextBoxes.Remove(this);
        _spellingWindow = null;
    }

    /// <summary>Underlines the marked words with dots in the theme's error color.</summary>
    private void DrawMisspelled(DrawingContext context, TextLayout layout, Point origin, Theme theme)
    {
        if (_misspelled.Count == 0 || _isPassword || !IsEffectivelyEnabled) return;
        var scale = Window!.LayoutScale;
        // Round dots two device pixels across (at least a point and a half), their own width apart.
        var size = MathF.Max(1.5f, MathF.Round(2 * scale) / scale);
        var composition = _buffer.Composition;
        foreach (var mark in _misspelled)
        {
            if ((IsFocused && IsBeingTyped(mark)) || (composition is { } composed && composed.Start < mark.End && mark.Start < composed.End)) continue;
            _rects.Clear();
            layout.GetSelectionBounds(ToShown(mark.Start), ToShown(mark.End), _rects);
            foreach (var rect in _rects)
            {
                var y = origin.Y + rect.Bottom - size;
                var count = Math.Max(1, (int)((rect.Width + size) / (size * 2)));
                // Centered under the word.
                var x = origin.X + rect.X + ((rect.Width - (count * size * 2 - size)) / 2);
                for (var i = 0; i < count; i++)
                {
                    context.FillRectangle(new Rect(x + (i * size * 2), y, size, size), theme.Error, new CornerRadius(size / 2));
                }
            }
        }
    }
    // ---- Looking up ------------------------------------------------------------------------------------------------

    /// <summary>The word at <paramref name="point"/> (in the box), or null where there is none: past the text, in a password, on spaces.</summary>
    private TextRange? WordAt(Point point)
    {
        if (_isPassword || _buffer.Length == 0 || ViewLayout() is not { } layout) return null;
        var origin = Origin(layout);
        var position = FromShown(layout.HitTest(new Point(point.X - origin.X, point.Y - origin.Y)));
        var (start, end) = layout.GetWordRange(ToShown(position));
        (start, end) = (FromShown(start), FromShown(end));
        if (end <= start) return null;
        // A run of spaces or punctuation is no word to look up.
        for (var i = start; i < end; i++)
        {
            if (char.IsLetterOrDigit(_buffer.Text[i])) return new TextRange(start, end);
        }
        return null;
    }

    /// <summary>
    /// Shows what the system knows of the text in <paramref name="range"/> (<see cref="IPlatformView.TryLookUp"/>),
    /// drawn again where the box shows it; false where the platform can't, or the text isn't shown (a password).
    /// </summary>
    private bool LookUp(TextRange range)
    {
        if (_isPassword || range.IsEmpty || Window is not { } window || ViewLayout() is not { } layout || _style is null) return false;
        var origin = Origin(layout);
        _rects.Clear();
        layout.GetSelectionBounds(ToShown(range.Start), ToShown(range.End), _rects);
        if (_rects.Count == 0) return false;
        var line = layout.Lines[layout.GetLineIndex(new TextPosition(ToShown(range.Start)))];
        var place = BoundsInWindow.Position;
        var baseline = new Point(place.X + origin.X + _rects[0].X, place.Y + origin.Y + line.Baseline);
        return window.LookUp(new LookUpText(_buffer.Text[range.Start..range.End], baseline, _style.Size));
    }

    protected internal override void OnGesture(GestureEventArgs e)
    {
        base.OnGesture(e);
        if (e.Handled || e.Kind != GestureKind.LookUp) return;
        // The selection, when the gesture is on it; else the word under it.
        var point = new Point(e.Position.X - BoundsInWindow.X, e.Position.Y - BoundsInWindow.Y);
        var word = WordAt(point);
        var selection = _buffer.Selection;
        var range = !selection.IsEmpty && word is { } w && w.Start < selection.End && selection.Start < w.End ? selection : word;
        if (range is { } found && LookUp(found)) e.Handled = true;
    }
}
