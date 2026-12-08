using System.Text;
using Cis.Platform;
using Cis.Text;

namespace Cis.UI;

/// <summary>What kind of edit changed a <see cref="TextBuffer"/>, which decides how edits merge into one undo step.</summary>
internal enum EditKind : byte
{
    /// <summary>Text typed or committed by an input method: consecutive typing merges.</summary>
    Typing,

    /// <summary>Deleting backward (Backspace): consecutive deletes merge.</summary>
    DeleteBackward,

    /// <summary>Deleting forward (Delete): consecutive deletes merge.</summary>
    DeleteForward,

    /// <summary>Anything else (paste, cut, a word deleted, text set by the app): an undo step of its own.</summary>
    Other,
}

/// <summary>
/// The model of an editable: its text, the selection (an anchor that stays and an active end that moves, with the
/// caret's affinity), the composition an input method is making, and the undo history. It knows nothing of layout;
/// the text box moves the selection with its <see cref="TextLayout"/>.
/// </summary>
/// <remarks>
/// <para>
/// Undo restores the text and the selection as they were. Consecutive edits of one kind that continue each other
/// (typing on at the caret, deleting on from it) merge into one step; moving the caret, or an edit of another kind,
/// starts a new one. A composition isn't recorded while it changes: committed, it is one typing edit from the text it
/// replaced to the text committed.
/// </para>
/// <para>Offsets are UTF-16. The buffer doesn't snap them to graphemes: the editable does, with its layout.</para>
/// </remarks>
internal sealed class TextBuffer
{
    /// <summary>How many undo steps are kept; the oldest go first.</summary>
    public const int UndoLimit = 500;

    private readonly StringBuilder _text = new();
    private readonly List<Edit> _undo = [];
    private readonly List<Edit> _redo = [];
    private string? _string = "";
    // Whether the next edit may merge into the last undo step: false once the caret moves on its own.
    private bool _canMerge;
    // What a composition replaced when it began, recorded as one edit when it is committed.
    private int _compositionStart;
    private string _compositionReplaced = "";
    private TextRange _compositionSelectionBefore;

    /// <summary>The text.</summary>
    public string Text => _string ??= _text.ToString();

    public int Length => _text.Length;

    /// <summary>Where the selection started: it stays while the active end moves.</summary>
    public int Anchor { get; private set; }

    /// <summary>The selection's moving end, where the caret is drawn, and the side it sticks to.</summary>
    public TextPosition Active { get; private set; }

    /// <summary>The selection, from its lower end to its higher one.</summary>
    public TextRange Selection => new(Math.Min(Anchor, Active.Offset), Math.Max(Anchor, Active.Offset));

    public bool HasSelection => Anchor != Active.Offset;

    /// <summary>The text an input method is composing, or null.</summary>
    public TextRange? Composition { get; private set; }

    /// <summary>Counts changes to the text, so a layout of it knows when it is stale.</summary>
    public int Version { get; private set; }

    public bool CanUndo => _undo.Count > 0 || Composition is not null;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>The text in <paramref name="range"/>.</summary>
    public string GetText(TextRange range) => _text.ToString(range.Start, range.Length);

    /// <summary>Replaces the whole text, as the app setting it does: the history is cleared and the caret goes to the end.</summary>
    public void SetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Composition = null;
        _text.Clear().Append(text);
        Changed();
        _undo.Clear();
        _redo.Clear();
        _canMerge = false;
        Anchor = text.Length;
        Active = new TextPosition(text.Length);
    }

    /// <summary>Selects from <paramref name="anchor"/> to <paramref name="active"/>; moving the caret this way ends an undo step.</summary>
    public void Select(int anchor, TextPosition active)
    {
        Anchor = Math.Clamp(anchor, 0, _text.Length);
        Active = active with { Offset = Math.Clamp(active.Offset, 0, _text.Length) };
        _canMerge = false;
    }

    /// <summary>Puts the caret at <paramref name="position"/>.</summary>
    public void Select(TextPosition position) => Select(position.Offset, position);

    /// <summary>
    /// Replaces <paramref name="range"/> with <paramref name="text"/>, puts the caret after it, and records the edit
    /// (merged into the last undo step when it continues it). Ends a composition first, keeping its text.
    /// </summary>
    public void Replace(TextRange range, string text, EditKind kind)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Composition is not null) FinishComposition();
        CheckRange(range);
        if (range.IsEmpty && text.Length == 0) return;
        var selectionBefore = Selection;
        var removed = GetText(range);
        Apply(range, text);
        Anchor = range.Start + text.Length;
        Active = new TextPosition(Anchor);
        Record(new Edit(range.Start, removed, text, selectionBefore, Selection, kind));
    }

    /// <summary>
    /// Makes <paramref name="text"/> the composition, replacing <paramref name="range"/> (the selection when the
    /// composition begins, then the composition), and selects <paramref name="selection"/> within it. Empty text
    /// removes the composition (and what it replaced stays removed).
    /// </summary>
    public void SetComposition(TextRange range, string text, TextRange selection)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckRange(range);
        if (Composition is null)
        {
            _compositionStart = range.Start;
            _compositionReplaced = GetText(range);
            _compositionSelectionBefore = Selection;
        }
        else if (range.Start < _compositionStart || range.End > Composition.Value.End)
        {
            // The input method replaces more than its composition: what it reaches into is part of what it replaced.
            var composition = Composition.Value;
            var before = range.Start < _compositionStart ? GetText(new TextRange(range.Start, _compositionStart)) : "";
            var after = range.End > composition.End ? GetText(new TextRange(composition.End, range.End)) : "";
            _compositionReplaced = before + _compositionReplaced + after;
            _compositionStart = Math.Min(_compositionStart, range.Start);
        }
        Apply(range, text);
        if (text.Length == 0)
        {
            Composition = null;
            Anchor = range.Start;
            Active = new TextPosition(range.Start);
            if (_compositionReplaced.Length > 0)
            {
                Record(new Edit(_compositionStart, _compositionReplaced, "", _compositionSelectionBefore, Selection, EditKind.Other));
            }
            return;
        }
        Composition = new TextRange(range.Start, range.Start + text.Length);
        Anchor = range.Start + Math.Min(selection.Start, text.Length);
        Active = new TextPosition(range.Start + Math.Min(selection.End, text.Length));
    }

    /// <summary>Ends the composition, keeping its text, which becomes one typing edit; the caret goes after it.</summary>
    public void FinishComposition()
    {
        if (Composition is not { } composition) return;
        Composition = null;
        Anchor = composition.End;
        Active = new TextPosition(composition.End);
        var inserted = GetText(composition);
        if (inserted.Length > 0 || _compositionReplaced.Length > 0)
        {
            Record(new Edit(_compositionStart, _compositionReplaced, inserted, _compositionSelectionBefore, Selection, EditKind.Typing));
        }
    }

    /// <summary>Undoes the last step (finishing a composition first); returns whether there was one.</summary>
    public bool Undo()
    {
        FinishComposition();
        if (_undo.Count == 0) return false;
        var edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Apply(new TextRange(edit.Start, edit.Start + edit.Inserted.Length), edit.Removed);
        _redo.Add(edit);
        Restore(edit.SelectionBefore);
        return true;
    }

    /// <summary>Redoes the last step undone; returns whether there was one.</summary>
    public bool Redo()
    {
        if (Composition is not null || _redo.Count == 0) return false;
        var edit = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Apply(new TextRange(edit.Start, edit.Start + edit.Removed.Length), edit.Inserted);
        _undo.Add(edit);
        Restore(edit.SelectionAfter);
        return true;
    }

    private void Restore(TextRange selection)
    {
        Anchor = selection.Start;
        Active = new TextPosition(selection.End);
        _canMerge = false;
    }

    private void Apply(TextRange range, string text)
    {
        _text.Remove(range.Start, range.Length).Insert(range.Start, text);
        Changed();
    }

    private void Changed()
    {
        _string = null;
        Version++;
    }

    private void Record(Edit edit)
    {
        _redo.Clear();
        if (_canMerge && _undo.Count > 0 && TryMerge(_undo[^1], edit, out var merged))
        {
            _undo[^1] = merged;
        }
        else
        {
            if (_undo.Count == UndoLimit) _undo.RemoveAt(0);
            _undo.Add(edit);
        }
        _canMerge = edit.Kind != EditKind.Other;
    }

    /// <summary>Whether <paramref name="next"/> continues <paramref name="last"/>: the same kind, from where it left off.</summary>
    private static bool TryMerge(Edit last, Edit next, out Edit merged)
    {
        merged = default;
        if (last.Kind != next.Kind) return false;
        switch (next.Kind)
        {
            // Typing on where the last typing ended (replacing nothing more).
            case EditKind.Typing when next.Removed.Length == 0 && next.Start == last.Start + last.Inserted.Length:
                merged = last with { Inserted = last.Inserted + next.Inserted, SelectionAfter = next.SelectionAfter };
                return true;
            // Backspace on: what it removes comes just before what was removed.
            case EditKind.DeleteBackward when next.Inserted.Length == 0 && last.Inserted.Length == 0 && next.Start + next.Removed.Length == last.Start:
                merged = last with { Start = next.Start, Removed = next.Removed + last.Removed, SelectionAfter = next.SelectionAfter };
                return true;
            // Delete on: what it removes comes just after, at the same offset.
            case EditKind.DeleteForward when next.Inserted.Length == 0 && last.Inserted.Length == 0 && next.Start == last.Start:
                merged = last with { Removed = last.Removed + next.Removed, SelectionAfter = next.SelectionAfter };
                return true;
            default:
                return false;
        }
    }

    private void CheckRange(TextRange range)
    {
        if (range.End > _text.Length) throw new ArgumentOutOfRangeException(nameof(range), $"{range} lies outside the text of {_text.Length}.");
    }

    /// <summary>An undo step: at <paramref name="Start"/>, <paramref name="Removed"/> became <paramref name="Inserted"/>.</summary>
    private readonly record struct Edit(int Start, string Removed, string Inserted, TextRange SelectionBefore, TextRange SelectionAfter, EditKind Kind);
}
