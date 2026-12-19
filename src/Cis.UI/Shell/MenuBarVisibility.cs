using Cis.Platform;

namespace Cis.UI;

/// <summary>
/// Whether a window draws the app's menu bar itself (<see cref="Window.MenuBarVisibility"/>), where the platform puts
/// the menus in the windows (<see cref="IPlatform.MenuBarInWindows"/>: Windows). The app's commands' shortcuts work
/// whichever it is.
/// </summary>
public enum MenuBarVisibility : byte
{
    /// <summary>
    /// As the window's frame has it: a row under the system's title bar (<see cref="TitleBarStyle.Standard"/>); none in a
    /// window whose title bar is overlaid (<see cref="TitleBarStyle.Overlay"/>), whose app draws the top of the window
    /// and places the menu bar there itself if it wants one (<see cref="AppMenuBar"/>); none either where the content
    /// has one placed.
    /// </summary>
    Automatic,

    /// <summary>Always: a row under the system's title bar, or in an overlaid title bar's strip, before the window's buttons.</summary>
    Visible,

    /// <summary>Never: the app's commands are reached by their shortcuts, or from a menu bar it places itself.</summary>
    Hidden,
}
