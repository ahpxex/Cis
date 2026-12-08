using System.Collections.Frozen;

namespace Cis.Platform.MacOS;

/// <summary>
/// The editing commands of AppKit's key bindings (the selectors of <c>NSStandardKeyBindingResponding</c> that
/// <c>doCommandBySelector:</c> passes), as the platform's <see cref="TextInputCommand"/>s. The user's own bindings
/// (<c>~/Library/KeyBindings</c>) name the same selectors, so they work too.
/// </summary>
internal static class TextInputSelectors
{
    private static readonly FrozenDictionary<string, TextInputCommand> s_commands = Build();

    /// <summary>Every selector with a command, for tests.</summary>
    internal static IEnumerable<KeyValuePair<string, TextInputCommand>> All => s_commands;

    /// <summary>The command a selector of the key bindings means, or null for one with no command here (<c>noop:</c>).</summary>
    public static TextInputCommand? Command(string selector) => s_commands.TryGetValue(selector, out var command) ? command : null;

    private static FrozenDictionary<string, TextInputCommand> Build()
    {
        var commands = new Dictionary<string, TextInputCommand>(StringComparer.Ordinal);
        // Movements, each also "AndModifySelection" to extend the selection.
        void Move(string name, TextCommandKind kind)
        {
            commands[name + ":"] = new TextInputCommand(kind);
            commands[name + "AndModifySelection:"] = new TextInputCommand(kind, Extend: true);
        }
        Move("moveLeft", TextCommandKind.MoveLeft);
        Move("moveRight", TextCommandKind.MoveRight);
        Move("moveBackward", TextCommandKind.MoveBackward);
        Move("moveForward", TextCommandKind.MoveForward);
        Move("moveUp", TextCommandKind.MoveUp);
        Move("moveDown", TextCommandKind.MoveDown);
        Move("moveWordLeft", TextCommandKind.MoveWordLeft);
        Move("moveWordRight", TextCommandKind.MoveWordRight);
        Move("moveWordBackward", TextCommandKind.MoveWordBackward);
        Move("moveWordForward", TextCommandKind.MoveWordForward);
        Move("moveToLeftEndOfLine", TextCommandKind.MoveLineLeft);
        Move("moveToRightEndOfLine", TextCommandKind.MoveLineRight);
        Move("moveToBeginningOfLine", TextCommandKind.MoveLineStart);
        Move("moveToEndOfLine", TextCommandKind.MoveLineEnd);
        Move("moveToBeginningOfParagraph", TextCommandKind.MoveParagraphStart);
        Move("moveToEndOfParagraph", TextCommandKind.MoveParagraphEnd);
        Move("moveToBeginningOfDocument", TextCommandKind.MoveDocumentStart);
        Move("moveToEndOfDocument", TextCommandKind.MoveDocumentEnd);
        Move("pageUp", TextCommandKind.MovePageUp);
        Move("pageDown", TextCommandKind.MovePageDown);
        // Option+Shift+Up and Down: a paragraph at a time, extending.
        commands["moveParagraphBackwardAndModifySelection:"] = new TextInputCommand(TextCommandKind.MoveParagraphStart, Extend: true);
        commands["moveParagraphForwardAndModifySelection:"] = new TextInputCommand(TextCommandKind.MoveParagraphEnd, Extend: true);
        // Home, End, Page Up and Page Down scroll a text view without moving its caret; an editable that doesn't
        // scroll on its own moves the caret instead, as a single-line field does.
        commands["scrollToBeginningOfDocument:"] = new TextInputCommand(TextCommandKind.MoveDocumentStart);
        commands["scrollToEndOfDocument:"] = new TextInputCommand(TextCommandKind.MoveDocumentEnd);
        commands["scrollPageUp:"] = new TextInputCommand(TextCommandKind.MovePageUp);
        commands["scrollPageDown:"] = new TextInputCommand(TextCommandKind.MovePageDown);

        commands["deleteBackward:"] = new TextInputCommand(TextCommandKind.DeleteBackward);
        // Control+Backspace takes the accent off a letter in a text view; here it deletes the letter.
        commands["deleteBackwardByDecomposingPreviousCharacter:"] = new TextInputCommand(TextCommandKind.DeleteBackward);
        commands["deleteForward:"] = new TextInputCommand(TextCommandKind.DeleteForward);
        commands["deleteWordBackward:"] = new TextInputCommand(TextCommandKind.DeleteWordBackward);
        commands["deleteWordForward:"] = new TextInputCommand(TextCommandKind.DeleteWordForward);
        commands["deleteToBeginningOfLine:"] = new TextInputCommand(TextCommandKind.DeleteToLineStart);
        commands["deleteToEndOfLine:"] = new TextInputCommand(TextCommandKind.DeleteToLineEnd);
        commands["deleteToEndOfParagraph:"] = new TextInputCommand(TextCommandKind.DeleteToParagraphEnd);

        commands["insertNewline:"] = new TextInputCommand(TextCommandKind.InsertNewline);
        commands["insertParagraphSeparator:"] = new TextInputCommand(TextCommandKind.InsertNewline);
        commands["insertLineBreak:"] = new TextInputCommand(TextCommandKind.InsertLineBreak);
        commands["insertNewlineIgnoringFieldEditor:"] = new TextInputCommand(TextCommandKind.InsertLineBreak);
        commands["insertTab:"] = new TextInputCommand(TextCommandKind.InsertTab);
        commands["insertTabIgnoringFieldEditor:"] = new TextInputCommand(TextCommandKind.InsertTab);
        commands["insertBacktab:"] = new TextInputCommand(TextCommandKind.InsertBacktab);
        commands["transpose:"] = new TextInputCommand(TextCommandKind.Transpose);
        commands["cancelOperation:"] = new TextInputCommand(TextCommandKind.Cancel);

        // The Edit menu's actions, which key bindings may name too.
        commands["selectAll:"] = new TextInputCommand(TextCommandKind.SelectAll);
        commands["copy:"] = new TextInputCommand(TextCommandKind.Copy);
        commands["cut:"] = new TextInputCommand(TextCommandKind.Cut);
        commands["paste:"] = new TextInputCommand(TextCommandKind.Paste);
        commands["undo:"] = new TextInputCommand(TextCommandKind.Undo);
        commands["redo:"] = new TextInputCommand(TextCommandKind.Redo);
        return commands.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>The Edit menu's actions and what they do in an editable.</summary>
    public static readonly (string Action, TextCommandKind Kind)[] EditActions =
    [
        ("undo:", TextCommandKind.Undo),
        ("redo:", TextCommandKind.Redo),
        ("cut:", TextCommandKind.Cut),
        ("copy:", TextCommandKind.Copy),
        ("paste:", TextCommandKind.Paste),
        ("selectAll:", TextCommandKind.SelectAll),
    ];

    /// <summary>
    /// Whether an editable can take <paramref name="kind"/>, as the Edit menu shows it: a read-only one only selects
    /// and copies, and a password is never copied or cut.
    /// </summary>
    public static bool Allows(TextCommandKind kind, TextInputOptions options)
    {
        if (options.Kind == TextInputKind.Password && kind is TextCommandKind.Copy or TextCommandKind.Cut) return false;
        return !options.IsReadOnly || kind is TextCommandKind.Copy or TextCommandKind.SelectAll;
    }
}
