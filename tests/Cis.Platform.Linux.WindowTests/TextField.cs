namespace Cis.Platform.Linux.WindowTests;

/// <summary>
/// A text input client that keeps its text, selection and composition as an editable does, drawn as one line of
/// characters 8 units wide from (10, 20).
/// </summary>
internal sealed class TextField(string text) : ITextInputClient
{
    public string Text { get; private set; } = text;

    public TextRange Selection { get; private set; } = TextRange.Caret(text.Length);

    public TextRange? Composition { get; private set; }

    public int Length => Text.Length;

    /// <summary>Replaces the text and the selection, as the app does.</summary>
    public void Reset(string text, TextRange selection)
    {
        Text = text;
        Selection = selection;
        Composition = null;
    }

    public string GetText(TextRange range) => Text[range.Start..range.End];

    public void SetSelection(TextRange selection) => Selection = selection;

    public void CommitText(string text, TextRange? replace = null)
    {
        var range = replace ?? Composition ?? Selection;
        Text = string.Concat(Text.AsSpan(0, range.Start), text, Text.AsSpan(range.End));
        Composition = null;
        Selection = TextRange.Caret(range.Start + text.Length);
    }

    public void SetComposition(string text, TextRange selection, TextRange? replace = null)
    {
        var range = replace ?? Composition ?? Selection;
        Text = string.Concat(Text.AsSpan(0, range.Start), text, Text.AsSpan(range.End));
        if (text.Length == 0)
        {
            Composition = null;
            Selection = TextRange.Caret(range.Start);
            return;
        }
        Composition = new TextRange(range.Start, range.Start + text.Length);
        Selection = new TextRange(range.Start + selection.Start, range.Start + selection.End);
    }

    public void FinishComposition() => Composition = null;

    public bool OnCommand(TextInputCommand command) => false;

    public Rect GetBounds(TextRange range) => new(10 + (range.Start * 8), 20, Math.Max(1, (range.End - range.Start) * 8), 16);

    public Rect GetUnionBounds(TextRange range) => GetBounds(range);

    public Rect VisibleBounds => new(10, 20, 380, 16);

    public int? GetOffsetAt(Point point) => null;
}
