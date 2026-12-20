namespace Cis.Platform;

/// <summary>
/// What the system and the places in it are called where the app runs (<see cref="IPlatform.SystemNames"/>), for what an
/// app writes to the user about them: a toast's “Show in Finder” is “Show in File Explorer” on Windows, a report that
/// “stays on this Mac” stays “on this PC”. Each is written as it would sit in a sentence (the Dock, the taskbar), with no
/// article.
/// </summary>
/// <remarks>
/// For where in the system's settings something is, an app says the settings app's name and takes the user there
/// (<see cref="ILaunchAtLogin.OpenSettings"/>, <see cref="IPermissions.OpenSettings"/>): the panes are named differently
/// on each system, and move between versions of one.
/// </remarks>
/// <param name="System">The operating system: <c>macOS</c>, <c>Windows</c>.</param>
/// <param name="Device">The computer as its user calls it: <c>Mac</c>, <c>PC</c>.</param>
/// <param name="Settings">The app where the user changes the system's settings: <c>System Settings</c>, <c>Settings</c>.</param>
/// <param name="RevealFile">The command that shows a file where it is, in the system's file manager: <c>Show in Finder</c>, <c>Show in File Explorer</c>.</param>
/// <param name="AppTile">Where the app's icon is while it runs (<see cref="IPlatform.AppTile"/>): <c>Dock</c>, <c>taskbar</c>.</param>
/// <param name="StatusArea">Where status items are (<see cref="IPlatform.CreateStatusItem"/>): <c>menu bar</c>, <c>notification area</c>.</param>
/// <param name="Password">
/// What the system's prompt asks the user for where biometry won't do (<see cref="IUserAuthentication"/>): <c>password</c>,
/// <c>Windows Hello PIN</c>.
/// </param>
public sealed record SystemNames(string System, string Device, string Settings, string RevealFile, string AppTile, string StatusArea, string Password)
{
    /// <summary>macOS's names.</summary>
    public static SystemNames MacOS { get; } = new("macOS", "Mac", "System Settings", "Show in Finder", "Dock", "menu bar", "password");

    /// <summary>Windows' names.</summary>
    public static SystemNames Windows { get; } = new("Windows", "PC", "Settings", "Show in File Explorer", "taskbar", "notification area", "Windows Hello PIN");

    /// <summary>The names on a Linux desktop running GNOME.</summary>
    public static SystemNames Gnome { get; } = new("Linux", "computer", "Settings", "Show in Files", "dash", "top bar", "password");

    /// <summary>The names on a Linux desktop running KDE Plasma.</summary>
    public static SystemNames Kde { get; } = new("Linux", "computer", "System Settings", "Show in Dolphin", "task manager", "system tray", "password");

    /// <summary>The names on another Linux desktop, which say what the thing is rather than what that desktop calls it.</summary>
    public static SystemNames Linux { get; } = new("Linux", "computer", "system settings", "Show in File Manager", "taskbar", "system tray", "password");
}
