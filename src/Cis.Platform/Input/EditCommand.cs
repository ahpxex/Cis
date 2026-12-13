namespace Cis.Platform;

/// <summary>
/// A command of the Edit menu, chosen or by its shortcut, that no text being edited took: the view's content performs
/// it on what it shows, such as pasting files onto a shelf or selecting all of a list's items
/// (<see cref="IViewHandler.OnEditCommand"/>). Text being edited takes these as its own commands
/// (<see cref="TextCommandKind"/>).
/// </summary>
public enum EditCommand : byte
{
    Undo,
    Redo,
    Cut,
    Copy,
    Paste,
    SelectAll,
}

/// <summary>Edit commands as text input names them.</summary>
public static class EditCommands
{
    /// <summary>The Edit menu's command <paramref name="kind"/> is, or null for an editing command that is none of them.</summary>
    public static EditCommand? Of(TextCommandKind kind) => kind switch
    {
        TextCommandKind.Undo => EditCommand.Undo,
        TextCommandKind.Redo => EditCommand.Redo,
        TextCommandKind.Cut => EditCommand.Cut,
        TextCommandKind.Copy => EditCommand.Copy,
        TextCommandKind.Paste => EditCommand.Paste,
        TextCommandKind.SelectAll => EditCommand.SelectAll,
        _ => null,
    };

    /// <summary>The editing command text being edited takes for <paramref name="command"/>.</summary>
    public static TextCommandKind ToTextCommand(EditCommand command) => command switch
    {
        EditCommand.Undo => TextCommandKind.Undo,
        EditCommand.Redo => TextCommandKind.Redo,
        EditCommand.Cut => TextCommandKind.Cut,
        EditCommand.Copy => TextCommandKind.Copy,
        EditCommand.Paste => TextCommandKind.Paste,
        EditCommand.SelectAll => TextCommandKind.SelectAll,
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, null),
    };
}
