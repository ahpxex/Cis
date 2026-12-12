using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Developer tools for an app, opened from any of its windows with their shortcut
/// (<see cref="DeveloperToolsShortcut"/>): the host sets them on the app (<see cref="Application.DeveloperTools"/>)
/// when tools are at hand, as <c>DesktopApp.Run</c> does in a development build of an app that allows automation.
/// </summary>
public interface IDeveloperTools
{
    /// <summary>
    /// The user pressed the shortcut in <paramref name="window"/>: open the tools on the app, or bring them to the
    /// front if they are open. Called on the UI thread, while the key is being handled; it must not block.
    /// </summary>
    void Open(Window window);
}

/// <summary>
/// The shortcut that opens developer tools, as in web browsers: Option-Command-I where keys follow Apple's conventions,
/// Control-Shift-I or F12 elsewhere.
/// </summary>
/// <remarks>
/// A window takes it before its elements do, a text box with focus included, and only while the app has developer
/// tools (<see cref="Application.DeveloperTools"/>); without them the key goes to the elements as any other. A key
/// held down opens them once: the window takes its repeats too, and does nothing with them.
/// </remarks>
public static class DeveloperToolsShortcut
{
    /// <summary>Whether <paramref name="e"/> is the shortcut under <paramref name="style"/>'s conventions.</summary>
    public static bool Matches(in KeyEvent e, KeyBindingStyle style)
    {
        if (e.Kind != KeyEventKind.Down) return false;
        if (style == KeyBindingStyle.Apple) return e.Key == Key.I && e.Modifiers == (KeyModifiers.Meta | KeyModifiers.Alt);
        return (e.Key == Key.I && e.Modifiers == (KeyModifiers.Control | KeyModifiers.Shift)) ||
            (e.Key == Key.F12 && e.Modifiers == KeyModifiers.None);
    }

    /// <summary>How the shortcut reads under <paramref name="style"/>'s conventions, for telling the user.</summary>
    public static string Describe(KeyBindingStyle style) => style == KeyBindingStyle.Apple ? "⌥⌘I" : "Ctrl+Shift+I or F12";
}
