namespace Cis.Platform.Windows.WindowTests;

/// <summary>A text input client that records what it was given: text committed and editing commands.</summary>
internal sealed class TextRecorder : ITextInputClient
{
    public List<string> Committed { get; } = [];

    public List<TextInputCommand> Commands { get; } = [];

    public int Length => 0;

    public TextRange Selection => default;

    public TextRange? Composition => null;

    public string GetText(TextRange range) => "";

    public void SetSelection(TextRange selection)
    {
    }

    public void CommitText(string text, TextRange? replace = null) => Committed.Add(text);

    public void SetComposition(string text, TextRange selection, TextRange? replace = null)
    {
    }

    public void FinishComposition()
    {
    }

    public bool OnCommand(TextInputCommand command)
    {
        Commands.Add(command);
        return true;
    }

    public Rect GetBounds(TextRange range) => default;

    public Rect GetUnionBounds(TextRange range) => default;

    public Rect VisibleBounds => default;

    public int? GetOffsetAt(Point point) => null;
}
