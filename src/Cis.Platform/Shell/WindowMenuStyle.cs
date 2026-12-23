namespace Cis.Platform;

/// <summary>How the app's menu bar shows in its windows, drawn by the app, where the system shows it nowhere (<see cref="IPlatform.MenusInWindows"/>).</summary>
public enum WindowMenuStyle : byte
{
    /// <summary>Not in the windows: the system shows the menu bar (<see cref="IPlatform.MenuBar"/>, macOS), or there is none (phones).</summary>
    None,

    /// <summary>A row of the menus' titles along the top of the window, each opening its menu, reached with Alt and F10 (Windows).</summary>
    Titles,

    /// <summary>
    /// One button in the title bar, beside the window's own, that opens a menu of all of them, F10 opening it too
    /// (Linux: the main menu of GNOME's and KDE's apps).
    /// </summary>
    Button,
}
