namespace Cis.UI;

public static partial class Markup
{
    /// <summary>
    /// Places the platform's own Edit menu in the app's menu bar (<see cref="Application.MenuBar"/>), here among the
    /// app's menus: after File, by convention. It has the editing commands of whatever has focus (undo, cut, copy,
    /// paste, select all) and what the system adds to it (dictation, emoji). A bar without one has it where the
    /// platform's convention puts it: on macOS, after the app's first menu.
    /// </summary>
    [RequiresContentBlock]
    public static StandardMenuEntry EditMenu() => Builder.Place(new StandardMenuEntry(StandardMenu.Edit));

    /// <summary>
    /// Places the platform's own Window menu in the app's menu bar (<see cref="Application.MenuBar"/>), here among the
    /// app's menus: before Help, by convention. It has the commands for the window in front (minimize, zoom, close) and
    /// the list of the app's windows. A bar without one has it after the app's last menu.
    /// </summary>
    [RequiresContentBlock]
    public static StandardMenuEntry WindowMenu() => Builder.Place(new StandardMenuEntry(StandardMenu.Window));

    /// <summary>
    /// The app's commands in the application menu of its menu bar (<see cref="Application.MenuBar"/>; on macOS, the
    /// menu with the app's name): after the platform's About item, before its Hide and Quit. Settings goes here, by
    /// convention: <c>MenuItem("Settings…", shortcut: KeyGesture.Shortcut(Key.Comma), onClick: ...)</c>.
    /// </summary>
    /// <param name="content">The block that builds the commands (<c>MenuItem</c>) and separators (<c>MenuSeparator</c>).</param>
    [RequiresContentBlock]
    public static ApplicationMenuEntry ApplicationMenu(Content content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var entry = Builder.Place(new ApplicationMenuEntry());
        Builder.FillPanel(entry.Items.Entries, content, Builder.Target.Theme);
        return entry;
    }
}
