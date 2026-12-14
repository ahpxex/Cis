using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

public partial class TextBox
{
    /// <summary>How many of the spell checker's suggestions the menu offers for a misspelled word.</summary>
    private const int MenuSuggestions = 5;

    /// <summary>The longest selection the menu offers to look up, in UTF-16 code units: a word or a phrase, not a passage.</summary>
    private const int LookUpLimit = 80;

    private Func<Menu>? _makeMenu;

    /// <summary>
    /// The box's own menu: for a misspelled word at the caret or selected, what it may be meant as, Ignore Spelling and
    /// Learn Spelling; Look Up for the word; then Cut, Copy, Paste and Select All. It shows on a secondary press, from
    /// the keyboard or assistive technology, where the app gives the box no menu of its own (<see cref="Element.ContextMenu"/>)
    /// and, while the box has focus, rather than the menu of what is around it.
    /// </summary>
    internal override Func<Menu>? BuiltInContextMenu => _makeMenu ??= MakeMenu;

    internal override bool BuiltInContextMenuFirst => IsFocused;

    /// <summary>Whether the menu that shows for the box is its own (the box has focus, or nothing around it makes one).</summary>
    private bool ShowsOwnMenu => Window.ContextMenuOwner(this) == this && ContextMenu is null;

    internal override void OnContextMenuRequested()
    {
        base.OnContextMenuRequested();
        // Its own menu acts on what is selected: focus comes here first, as it is for typing.
        if (ShowsOwnMenu && !IsFocused) _ = Focus();
    }

    /// <summary>
    /// A secondary press about to show the box's own menu: the word under it is selected, unless the press is in the
    /// selection, which the menu then acts on.
    /// </summary>
    private void PreparePressedMenu(PointerEventArgs e)
    {
        if (!ShowsOwnMenu || ViewLayout() is not { } layout) return;
        if (!IsFocused) _ = Focus();
        var told = EndComposition();
        var hit = Hit(layout, e);
        var selection = _buffer.Selection;
        if (!selection.IsEmpty && hit.Offset >= selection.Start && hit.Offset <= selection.End)
        {
            NotifyTextInputChanged(told);
            return;
        }
        if (!_isPassword && WordAt(e.GetPosition(this)) is { } word) _buffer.Select(word.Start, new TextPosition(word.End, CaretAffinity.Upstream));
        else _buffer.Select(hit.Offset, hit);
        _goalX = null;
        SelectionMoved(told | TextInputChanges.Selection);
    }

    /// <summary>The misspelled word the menu acts on: the mark at the caret, or the one the selection is on.</summary>
    private TextRange? MarkAtSelection()
    {
        var selection = _buffer.Selection;
        foreach (var mark in _misspelled)
        {
            if (selection.IsEmpty ? mark.Start <= selection.Start && selection.Start <= mark.End : mark.Start < selection.End && selection.Start < mark.End)
                return mark;
        }
        return null;
    }

    /// <summary>What Look Up is offered for: the selection (a word or a phrase), or the word at the caret.</summary>
    private TextRange? LookUpRange()
    {
        if (_isPassword) return null;
        var selection = _buffer.Selection;
        if (!selection.IsEmpty)
        {
            if (selection.Length > LookUpLimit) return null;
            var text = _buffer.Text.AsSpan(selection.Start, selection.Length);
            return text.Trim().Length == 0 || text.ContainsAny('\n', '\r') ? null : selection;
        }
        if (ViewLayout() is not { } layout) return null;
        var (start, end) = layout.GetWordRange(ToShown(new TextPosition(selection.Start)));
        (start, end) = (FromShown(start), FromShown(end));
        for (var i = start; i < end; i++)
        {
            if (char.IsLetterOrDigit(_buffer.Text[i])) return new TextRange(start, end);
        }
        return null;
    }

    private Menu MakeMenu()
    {
        var menu = new Menu();
        var editable = !_isReadOnly && IsEffectivelyEnabled;
        if (editable && SpellingApplies && MarkAtSelection() is { } mark && _spellingDocument is { } document)
        {
            var text = _buffer.Text;
            var word = text[mark.Start..mark.End];
            var suggestions = document.Suggest(text, mark, _spellingLanguage);
            for (var i = 0; i < suggestions.Count && i < MenuSuggestions; i++)
            {
                var suggestion = suggestions[i];
                var item = new MenuItem(suggestion);
                item.Click += () => Correct(mark, word, suggestion);
                menu.Add(item);
            }
            if (suggestions.Count == 0) menu.Add(new MenuItem("No Guesses Found") { IsEnabled = false });
            menu.Add(new MenuSeparator());
            var ignore = new MenuItem("Ignore Spelling");
            ignore.Click += () => Ignore(word);
            menu.Add(ignore);
            var learn = new MenuItem("Learn Spelling");
            learn.Click += () => Learn(word);
            menu.Add(learn);
            menu.Add(new MenuSeparator());
        }
        if (Window is { SupportsLookUp: true } && LookUpRange() is { } range)
        {
            var phrase = _buffer.Text[range.Start..range.End].Trim();
            var lookUp = new MenuItem($"Look Up “{phrase}”");
            lookUp.Click += () => LookUpAgain(range, phrase);
            menu.Add(lookUp);
            menu.Add(new MenuSeparator());
        }
        var selected = !_buffer.Selection.IsEmpty && !_isPassword;
        menu.Add(Command("Cut", Key.X, TextCommandKind.Cut, editable && selected));
        menu.Add(Command("Copy", Key.C, TextCommandKind.Copy, selected));
        menu.Add(Command("Paste", Key.V, TextCommandKind.Paste, editable && Window?.Clipboard is not null));
        menu.Add(new MenuSeparator());
        menu.Add(Command("Select All", Key.A, TextCommandKind.SelectAll, _buffer.Length > 0));
        return menu;
    }

    private MenuItem Command(string text, Key key, TextCommandKind kind, bool enabled)
    {
        var item = new MenuItem(text) { Shortcut = KeyGesture.Shortcut(key), IsEnabled = enabled };
        item.Click += () => _ = Execute(new TextInputCommand(kind));
        return item;
    }

    /// <summary>Puts <paramref name="suggestion"/> in place of the misspelled word, if it is still there.</summary>
    private void Correct(TextRange mark, string word, string suggestion)
    {
        if (_isReadOnly || mark.End > _buffer.Length || _buffer.GetText(mark) != word) return;
        Edit(mark, suggestion, EditKind.Other);
    }

    /// <summary>Stops marking <paramref name="word"/> in this box, until it leaves its window.</summary>
    private void Ignore(string word)
    {
        _spellingDocument?.Ignore(word);
        DropMarks(word);
    }

    /// <summary>Teaches the user's dictionary <paramref name="word"/>: no box of the app marks it again.</summary>
    private void Learn(string word)
    {
        if (Window is not { SpellChecker: { } checker } window) return;
        checker.Learn(word);
        if (window.Application is { } application)
        {
            foreach (var each in application.Windows) each.ForgetMisspelled(word);
        }
        else
        {
            window.ForgetMisspelled(word);
        }
    }

    /// <summary>Drops the marks on <paramref name="word"/>, which the checker now knows, and checks again.</summary>
    internal void DropMarks(string word)
    {
        var text = _buffer.Text;
        var kept = 0;
        for (var i = 0; i < _misspelled.Count; i++)
        {
            var mark = _misspelled[i];
            if (!text.AsSpan(mark.Start, mark.Length).Equals(word, StringComparison.Ordinal)) _misspelled[kept++] = mark;
        }
        if (kept != _misspelled.Count)
        {
            _misspelled.RemoveRange(kept, _misspelled.Count - kept);
            InvalidateVisual();
        }
        // An answer on its way may still mark it.
        _spellingSerial++;
        if (IsFocused) CheckSpellingSoon(TimeSpan.Zero);
        UpdateSpellingRegistration();
    }

    /// <summary>Looks up <paramref name="phrase"/>, if it is still where the menu found it.</summary>
    private void LookUpAgain(TextRange range, string phrase)
    {
        if (range.End > _buffer.Length || !_buffer.GetText(range).Contains(phrase, StringComparison.Ordinal)) return;
        _ = LookUp(range);
    }
}
