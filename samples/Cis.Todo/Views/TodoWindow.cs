using Cis.Platform;
using Cis.UI;
using static Cis.UI.Markup;

namespace Cis.Todo;

/// <summary>The app's window: the sidebar beside the reminders of what it shows.</summary>
/// <remarks>
/// Shortcuts anywhere in the window (Command on a Mac, Control elsewhere): N makes a reminder after the chosen one,
/// F goes to the search box. Up and Down choose a reminder when nothing has the keyboard.
/// </remarks>
public static class TodoWindow
{
    public static readonly Size DefaultSize = new(900, 640);

    /// <summary>
    /// Opens the window. Its title bar is overlaid, as in Apple's apps: the sidebar's color runs up behind the window's
    /// buttons, and both columns keep what they show clear of the strip the buttons sit in.
    /// </summary>
    public static Window Create(TodoView view, Prop<Theme>? theme = null, Size? size = null, Action? onClosed = null) =>
        Window("Reminders", size: size ?? DefaultSize, theme: theme, titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true,
            onClosed: onClosed, content: () => Content(view));

    private static void Content(TodoView view)
    {
        Grid(columns: [GridLength.Pixels(Sidebar.Width), Fill()], onKeyDown: e => OnKey(view, e), content: () =>
        {
            Sidebar.Build(view, column: 0);
            ReminderPane.Build(view, column: 1);
        });
    }

    /// <summary>The modifier app shortcuts use here: Command on Apple platforms, Control elsewhere.</summary>
    public static KeyModifiers Shortcut => OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? KeyModifiers.Meta : KeyModifiers.Control;

    private static void OnKey(TodoView view, KeyEventArgs e)
    {
        if (e.Kind != KeyEventKind.Down) return;
        if (e.Modifiers == Shortcut && e.Key == Key.N)
        {
            view.Add(view.Selected.Peek());
        }
        else if (e.Modifiers == Shortcut && e.Key == Key.F && view.SearchBox is { } search)
        {
            search.Focus();
            search.SelectAll();
        }
        else if (e.Modifiers == KeyModifiers.None && e.Source is not Cis.UI.TextBox && e.Key is Key.ArrowUp or Key.ArrowDown)
        {
            view.MoveSelection(e.Key == Key.ArrowUp ? -1 : 1);
        }
        else
        {
            return;
        }
        e.Handled = true;
    }
}
