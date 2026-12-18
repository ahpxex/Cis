using System.Text;

namespace Cis.Platform.Windows.WindowTests;

/// <summary>A plain editable for the window tests: a string with a selection and a composition, recording commands.</summary>
internal sealed class Editable : ITextInputClient
{
    public StringBuilder Text { get; } = new();
    public TextRange Selection { get; set; }
    public TextRange? Composition { get; set; }
    public List<TextInputCommand> Commands { get; } = [];
    public Point? LastPoint { get; private set; }

    /// <summary>Where every range's first line is drawn, in the view's coordinates.</summary>
    public Rect Bounds { get; set; } = new(10, 20, 30, 16);

    /// <summary>Where every range is drawn whole: two lines, starting where <see cref="Bounds"/> does.</summary>
    public Rect UnionBounds { get; set; } = new(10, 20, 60, 32);

    /// <summary>Where the text can show, in the view's coordinates.</summary>
    public Rect VisibleBounds { get; set; } = new(5, 15, 100, 50);

    public int Length => Text.Length;

    public string GetText(TextRange range) => Text.ToString(range.Start, range.Length);

    public void SetSelection(TextRange selection) => Selection = selection;

    public void CommitText(string text, TextRange? replace = null)
    {
        var target = replace ?? Composition ?? Selection;
        Text.Remove(target.Start, target.Length).Insert(target.Start, text);
        Composition = null;
        Selection = TextRange.Caret(target.Start + text.Length);
    }

    public void SetComposition(string text, TextRange selection, TextRange? replace = null)
    {
        var target = replace ?? Composition ?? Selection;
        Text.Remove(target.Start, target.Length).Insert(target.Start, text);
        Composition = text.Length == 0 ? null : new TextRange(target.Start, target.Start + text.Length);
        Selection = new TextRange(target.Start + selection.Start, target.Start + selection.End);
    }

    public void FinishComposition() => Composition = null;

    public bool OnCommand(TextInputCommand command)
    {
        Commands.Add(command);
        return true;
    }

    public Rect GetBounds(TextRange range) => Bounds;

    public Rect GetUnionBounds(TextRange range) => UnionBounds;

    public int? GetOffsetAt(Point point)
    {
        LastPoint = point;
        return Math.Min(Length, 1);
    }
}
